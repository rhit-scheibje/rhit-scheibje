"""Local semantic target selection and strict original-pixel compositing.
No user text; category names/prompts are a fixed allowlist. No network at inference.
"""
import argparse
import sys
from pathlib import Path
import numpy as np
from PIL import Image, ImageFilter

# target, protected objects, max fraction of image. Confidence values below
# are conservative heuristics, not calibrated probabilities.
POLICY = {
    "countertop": ("kitchen countertop work surface", ["kitchen cabinet doors", "kitchen sink", "stovetop", "wall backsplash", "floor"], .35),
    "backsplash": ("kitchen backsplash surface between countertop and upper cabinets", ["countertop", "cabinet doors", "window", "appliances"], .30),
    "cabinets": ("kitchen cabinet door and drawer front surfaces", ["countertop", "cabinet handles", "sink", "appliance", "floor"], .55),
    "flooring": ("visible interior floor surface", ["furniture", "baseboard", "walls", "rug"], .55),
    "wall": ("visible interior wall surface", ["window", "door", "furniture", "floor", "cabinet"], .55),
    "furniture": ("existing furniture upholstery or furniture exterior surface", ["floor", "wall", "windows", "countertop", "cabinet"], .42),
}
MIN_FRACTION = .002
MIN_SCORE = .60
MARGIN = .10

class UncertainMask(Exception):
    pass
class BadAlignment(Exception):
    pass

def read_rgb(filename):
    with Image.open(filename) as im:
        return im.convert("RGB")

def verify_mask(mask, category):
    values = np.asarray(mask)
    fraction = np.count_nonzero(values) / values.size
    if not (MIN_FRACTION <= fraction <= POLICY[category][2]):
        raise UncertainMask(f"Target fraction {fraction:.3f} is outside bounds")
    return fraction

def segment(room, category, model_folder, output):
    import torch
    from transformers import CLIPSegProcessor, CLIPSegForImageSegmentation
    image = read_rgb(room)
    target, protected, _ = POLICY[category]
    prompts = [target, *protected]
    # CPU only: avoids a second GPU-memory allocation.
    processor = CLIPSegProcessor.from_pretrained(model_folder, local_files_only=True)
    model = CLIPSegForImageSegmentation.from_pretrained(
        model_folder, local_files_only=True, use_safetensors=True
    ).eval().to("cpu")
    # Use a square image containing the entire frame, not a center crop; map the
    # predicted square mask back to the original aspect ratio. Process prompts
    # one at a time to keep CPU memory use low.
    square = image.resize((352, 352), Image.Resampling.BICUBIC)
    predictions = []
    with torch.inference_mode():
        for prompt in prompts:
            inputs = processor(text=[prompt], images=[square], padding=True, return_tensors="pt")
            logits = model(**inputs).logits
            if logits.ndim == 3 and logits.shape[0] == 1:
                logits = logits[0]
            if logits.ndim != 2:
                raise UncertainMask("Unexpected segmentation dimensions")
            predictions.append(torch.sigmoid(logits).cpu().numpy())
    scores = np.stack(predictions)
    if not np.isfinite(scores).all():
        raise UncertainMask("Non-finite segmentation scores")
    target_score = scores[0]
    protected_score = scores[1:].max(axis=0)
    selected = (target_score >= MIN_SCORE) & (target_score >= protected_score + MARGIN)
    mask = Image.fromarray((selected.astype(np.uint8) * 255), mode="L")
    # Erode at source mask resolution: never expand into unrelated areas.
    mask = mask.filter(ImageFilter.MinFilter(3)).resize(image.size, Image.Resampling.NEAREST)
    verify_mask(mask, category)
    mask.save(output, format="PNG")

def composite(room, mask_file, candidate, output, category):
    original = read_rgb(room)
    rendered = read_rgb(candidate)
    with Image.open(mask_file) as mask:
        mask = mask.convert("L")
    if mask.size != original.size:
        raise UncertainMask("Mask size does not match room")
    # Insist on a binary, backend-generated mask.
    alpha = np.asarray(mask)
    if not np.isin(alpha, [0, 255]).all():
        raise UncertainMask("Mask is not binary")
    verify_mask(mask, category)
    orig_ratio = original.width / original.height
    candidate_ratio = rendered.width / rendered.height
    if abs(candidate_ratio / orig_ratio - 1) > .10:
        raise BadAlignment("Candidate geometry differs too much")
    rendered = rendered.resize(original.size, Image.Resampling.LANCZOS)
    # Feather strictly inward: min() with the binary mask means no changed pixel
    # can ever leak outside it. Preserve original RGB values exactly outside.
    radius = max(1.0, min(original.size) * .004)
    soft = np.asarray(mask.filter(ImageFilter.GaussianBlur(radius)))
    weights = np.minimum(alpha, soft).astype(np.float32) / 255.0
    old = np.asarray(original)
    new = np.asarray(rendered)
    result = old.copy()
    pixels = weights > 0
    blend = weights[pixels, None]
    result[pixels] = np.rint(old[pixels] * (1 - blend) + new[pixels] * blend).astype(np.uint8)
    if not np.array_equal(result[alpha == 0], old[alpha == 0]):
        raise BadAlignment("Outside pixels changed")
    Image.fromarray(result, mode="RGB").save(output, format="PNG")

def main():
    p = argparse.ArgumentParser()
    sub = p.add_subparsers(dest="mode", required=True)
    for name in ("segment", "composite"):
        s = sub.add_parser(name)
        s.add_argument("--room", required=True)
        s.add_argument("--mask", required=True)
        s.add_argument("--category", required=True, choices=POLICY.keys())
        if name == "segment": s.add_argument("--model", required=True)
        else:
            s.add_argument("--candidate", required=True)
            s.add_argument("--output", required=True)
    a = p.parse_args()
    try:
        if a.mode == "segment": segment(a.room, a.category, a.model, a.mask)
        else: composite(a.room, a.mask, a.candidate, a.output, a.category)
    except UncertainMask as e:
        print(str(e), file=sys.stderr)
        sys.exit(3)
    except BadAlignment as e:
        print(str(e), file=sys.stderr)
        sys.exit(4)

if __name__ == "__main__":
    main()
