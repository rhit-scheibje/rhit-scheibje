# Interior Design Demo — v3: minimal-edit mode

Upload a room and reference image, select countertop / backsplash / cabinets /
flooring / wall finish / furniture finish, then click Combine. There is no
manual rectangle. The C# backend detects the existing surface automatically
and edits the smallest confidently detected region, preserving the rest.

## What's new relative to V2

- A local CLIPSeg segmentation model automatically finds the requested category
  on the ORIGINAL room image, before invoking FLUX. It rejects empty, too large,
  or low-score masks instead of allowing full-scene edits.
- Category-specific protected surfaces are excluded where their segmentation
  scores compete with the target. The mask is eroded inward; the blend never
  extends outside it.
- FLUX.2 Klein still generates a candidate image internally from the two
  references; that candidate is NOT delivered directly. The result is composed
  from the original decoded room pixels and candidate pixels confined to the
  selected automatic mask. Original dimensions are preserved after EXIF
  orientation; no global resize or filter is applied to the returned room.
- Firmware/model output isn't trusted to preserve unrelated pixels. The
  compositing helper explicitly checks equality outside the mask.
- Existing furniture and walls are only refinished; the prompt does not ask for
  new objects, major architectural changes, or a redesign.

## Run on Windows

Use .NET 10 (already installed on your computer); SkiaSharp is used instead
of ImageSharp and has no Six Labors license key requirement.

1. Extract the ZIP into a new directory in the repo or replace previous
   demo source (delete old bin/ and obj/). If you have existing
   V2 models and sd/ folders, move/copy them here. They are gitignored.
2. Ensure the local FLUX model is set up; if not, run:

       powershell -ExecutionPolicy Bypass -File .\setup-model.ps1

   This downloads only the three inference components (~5.3 GB total).
3. Download a recent Windows x64 Vulkan build of stable-diffusion.cpp:
   https://github.com/leejet/stable-diffusion.cpp/releases .
   Put sd-cli.exe plus the bundled DLLs inside sd/ (not a nested folder).
   If you already have the engine elsewhere, set FLUX_CLI to its full path.
4. Install Tesseract OCR with English language data:
   https://tesseract-ocr.github.io/tessdoc/Installation.html .
   If not on PATH/the standard Windows installation location, set:

       $env:TESSERACT_PATH = "C:\Program Files\Tesseract-OCR\tesseract.exe"

5. In the Python environment you already use for image models, run:

       powershell -ExecutionPolicy Bypass -File .\setup-segmentation.ps1

   It installs missing CPU PyTorch/torchvision and Python packages, and
   downloads only CLIPSeg safetensors and configuration files into
   models/clipseg. This additional segmentation model has about 0.2B
   parameters (~0.6 GB weights; Python packages may require extra disk).
   If necessary, set SEGMENT_PYTHON to the exact full path of your configured
   Python executable. SEGMENT_MODEL can point to another trusted local copy
   of the same segmentation model. No network is used during segmentation.
6. Start the app using the same PowerShell environment:

       dotnet restore
       dotnet run

   Open http://127.0.0.1:5080 . If setup is incomplete, the banner identifies
   missing components and the API rejects requests with a setup error.

The local model uses Vulkan with CPU offload. Inference could take several
minutes or fail on some older GPUs; this hardware has not been tested.
No per-image API fees or cloud accounts. No images are sent outside the PC.
Model files are not bundled. The engine is reloaded per request for this
demo; a persistent model server is preferred for production.

## Test

Run the deterministic pixel-preservation tests:

    python test_minimal_edit.py

The tests use Pillow and NumPy. They exercise actual compositing on synthetic
pixels; compare all outside-mask pixels to the original; verify output size;
reject empty, all-white, non-binary masks and large aspect-ratio differences.
These tests passed when the project was prepared.

With the C# server running, optionally run:

    python smoke_test.py

This checks request rejection (no AI execution). The creation environment
did not have .NET or the model weights, so C# build, actual semantic
segmentation, OCR integration, and FLUX inference remain untested.

## Safety and quality limitations

Only three inputs are allowed, a server-controlled category and two uploaded
images. No free-form prompt, arbitrary provider/model, user-supplied mask,
or URLs. The server strips metadata, validates decoded image format and
dimensions, bounds uploads, and requires local OCR input/output checks.
The editor sees only fixed system-owned prompt text and the two normalized
images. There are no external tools or privileged credentials.

The automatic mask is a conservative, heuristic CLIPSeg prediction,
not a perfect or calibrated semantic boundary. It may reject good photos,
miss thin surfaces or select some wrong pixels; the mask guarantee is only
for pixels outside the DETECTED mask, after original-image normalization
(EXIF orientation and alpha flattening). It does not guarantee perfect
semantic preservation or that pixels inside the mask are geometrically
aligned. The candidate remains generative internally, but only the
localized composite is returned. This is not a true masked-denoising model.
Output OCR detects some readable text but cannot comprehensively prevent
visual prompt injections, harmful imagery or hidden instructions.

For production, add robust independent image/semantic moderation and target
mask validation, output scope/geometry validation, auth, quotas, safe
storage/retention and adversarial tests. Fail closed on uncertain input or
moderation errors. Keep this demo on localhost for trusted testing.
Do not expose it to public users.

## Future provider

LocalFluxComposer produces the candidate; MinimalEditComposer controls
segmentation and final compositing. For a paid provider, replace the
candidate generator with a Flare/Sunburst adapter (using documented API,
credentials stored server-side), and retain the minimal-edit wrapper.
Where your chosen provider supports masks, pass the authorized mask to
the edit call as well, retaining the final compositing check. No paid
API adapter or paid model call is included.

Sources:
- https://huggingface.co/CIDAS/clipseg-rd64-refined (Apache 2.0)
- https://huggingface.co/docs/transformers/model_doc/clipseg
- https://github.com/leejet/stable-diffusion.cpp/blob/master/docs/models/flux2.md
- https://huggingface.co/leejet/FLUX.2-klein-4B-GGUF
