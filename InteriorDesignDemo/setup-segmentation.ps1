# Run in your existing Python virtual environment (if available).
# Uses CPU inference for the small extra segmentation model.
$ErrorActionPreference = 'Stop'
$python = (Get-Command python -ErrorAction Stop).Source
& $python -c "import torch, torchvision"
if ($LASTEXITCODE -ne 0) {
    & $python -m pip install torch torchvision --index-url https://download.pytorch.org/whl/cpu
    if ($LASTEXITCODE -ne 0) { throw 'PyTorch installation failed.' }
}
& $python -m pip install "transformers>=4.57,<6" pillow numpy huggingface_hub
if ($LASTEXITCODE -ne 0) { throw 'Segmentation dependency installation failed.' }
$model = Join-Path $PSScriptRoot 'models\clipseg'
& $python -c "import sys; from huggingface_hub import snapshot_download; snapshot_download(repo_id='CIDAS/clipseg-rd64-refined', local_dir=sys.argv[1], allow_patterns=['*.json','*.txt','*.model','model.safetensors'])" $model
if ($LASTEXITCODE -ne 0) { throw 'Segmentation model download failed.' }
if (-not (Test-Path (Join-Path $model 'model.safetensors'))) { throw 'Missing safetensors model.' }
Write-Host "Segmentation ready. Use the same Python virtual environment when starting dotnet run."
Write-Host "Or set SEGMENT_PYTHON to: $python"
