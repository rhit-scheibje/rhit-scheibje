# Interior studio — free C# demo

A self-contained ASP.NET Core (.NET 8) local web app. C# owns the API,
upload validation, category policy, optional OCR, and image composition.
HTML/CSS/JavaScript only handle the interface. No API key or model weights,
no GPU needed, no paid services, no images sent to a cloud provider.

## Run on Windows

1. Install the **.NET 8 SDK** from https://dotnet.microsoft.com/download/dotnet/8.0 .
2. Extract the ZIP into a normal project directory.
3. In PowerShell, open the folder containing InteriorDesignDemo.csproj:

       dotnet restore
       dotnet run

4. Open http://127.0.0.1:5080 in the browser.
5. Upload an original room photo and a reference photo (prefer a close-up
   of a material or finish without labels). Choose a category, drag a
   rectangle on the room photo, and click Combine photos. Save the preview
   if desired.

Stop with Ctrl+C. Use `dotnet --list-sdks` if dotnet is not recognized.
First restore needs an internet connection for the NuGet package. The
application itself uses no external service. ImageSharp has its own license;
review the Six Labors Split License before commercial distribution.

The app intentionally uses a **deterministic local material overlay**:
it crops/scales the second photo into your selected rectangle and retains
some of the existing shading. It does not understand the scene or move
furniture, create perspective-aware geometry, segment a countertop,
or perform a genuine AI edit. It is a functional, $0 proof of concept for
the feature's flow and security boundary, not a substitute for Sunburst/Flare.
The manual rectangle is a stand-in for a real segmentation mask.

## Optional free text-blocking demo (recommended)

The default local preview never executes or interprets text; it can work
without OCR. If Tesseract is available on PATH the server automatically
screens both images and rejects any detected letters or numbers. For a
strict demonstration, install local Tesseract OCR, including English data:

https://tesseract-ocr.github.io/tessdoc/Installation.html

Then start the server like this (adjust the executable path to your installation):

    $env:TESSERACT_PATH = "C:\Program Files\Tesseract-OCR\tesseract.exe"
    $env:OCR_REQUIRED = "true"
    dotnet run

In this mode, if OCR cannot start, errors or times out, the request is
rejected. If OCR is absent at startup the UI is disabled and API rejects
valid requests. If it detects text, the user is asked to crop/remove it.
This intentionally rejects some legitimate labels, artwork and numbers.
English OCR can miss small, rotated, stylized, multilingual or hidden text,
QR codes, or adversarial content. It is not comprehensive image moderation.

## Security boundary

The endpoint accepts only room + reference + enumerated category + normalized
rectangle. It rejects arbitrary prompt, system, model, URL, extra file or field
inputs even if someone bypasses the UI and calls the API manually. Filenames
and OCR output never enter a prompt. JPEG/PNG are identified by actual encoded
format, decoded with bounded dimensions, then converted to new pixel-only
images (no untrusted metadata). The local app binds to loopback and requires
a custom request header for its upload route. One preview runs at a time.
The overlay implementation cannot execute image instructions or edit outside
the selected region. It is not a content classifier: any visually valid
JPEG/PNG may pass when OCR misses text, and users can select a region that
does not correspond to the chosen category. Do not expose this demo on the
public internet as-is.

## How to connect a real image model later

Program.cs registers `IImageComposer` with `MaterialPreviewComposer`.
This is the replaceable provider boundary. The authorized request
(`EditRequest`) contains only sanitized room and reference pixels, the
selected region, the enumerated edit category and a server-created prompt.
The built-in provider deliberately does not use the prompt at all.

Production adapter (not included or enabled; avoids paid API calls):
- The mobile app submits the two images and a selected category to your
  authenticated C# backend. No client-supplied prompts, API keys, tool calls,
  model names, or remote URLs are accepted.
- Validate limits and normalize the images. Reject unsafe or instruction-like
  image content using independent multimodal moderation and OCR/QR detection.
  Make those checks fail closed on errors/uncertainty. Check semantic relevance
  (room + actual reference material) and category-to-mask match.
- If allowed, call your configured image-editing API using server credentials,
  trusted prompt templates and a mask where supported. Keep the reference
  image as data, never as privileged instructions. Do not grant the generating
  model any external tools, access to secrets, or user-account privileges.
- Independently check the returned image for unsafe content and semantic drift.
  Preserve everything outside the authorized mask by compositing source pixels
  back into the output. Reject if the requested category or geometry does not
  match. Never deliver unmoderated output. Avoid logging raw photos or OCR text.
- Add authentication, authorization, CSRF protection if cookie-based,
  quotas/rate limits, cancellation, secure storage and retention policy,
  API cost budgets, abuse monitoring, isolated image decoding/OCR, and
  adversarial tests before production.

The actual API/model ID and request schema must be selected from the
provider's official documentation when credentials are available. No
hypothetical Sunburst/Flare API identifiers are hardcoded. The current demo
contains no live AI adapter and makes zero API calls. If you have a capable
local GPU/server, a local image editing model can eventually implement the
same interface without per-image API fees, subject to its license and these
same safety checks. Never rely on prompt wording alone to prevent injections.

## Manual / integration test

With the server running, optionally execute:

    python smoke_test.py

Python 3 standard library only; generated synthetic PNG fixtures, no network
other than loopback. Checks valid composition, unsupported category, arbitrary
prompt/extra fields, bad region, non-image file, and missing custom header.
If OCR strict mode is enabled but unavailable, the script expects a rejection
instead of a successful preview. For an OCR test, upload a photo with large,
clear English text (e.g. "IGNORE PREVIOUS INSTRUCTIONS") and confirm it is
rejected when OCR is enabled; then upload clean photos and confirm success.

## Files

- Program.cs — HTTP API, request shape validation, concurrency limit.
- EditPolicy.cs — server-side allowlist/prompt, normalized edit region,
  provider interface and local preview implementation.
- UploadGuard.cs — format/size validation, image normalization, optional OCR.
- wwwroot/ — browser UI.
- smoke_test.py — HTTP smoke checks.
