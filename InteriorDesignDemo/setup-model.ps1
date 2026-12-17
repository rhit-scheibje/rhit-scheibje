# Downloads just the three compatible model components, no paid API.
# Run from PowerShell: powershell -ExecutionPolicy Bypass -File .\setup-model.ps1
$ErrorActionPreference = 'Stop'
$dir = Join-Path $PSScriptRoot 'models'
New-Item -ItemType Directory -Path $dir -Force | Out-Null
$files = @(
    @{ Name = 'flux-2-klein-4b-Q4_0.gguf'; Url = 'https://huggingface.co/leejet/FLUX.2-klein-4B-GGUF/resolve/main/flux-2-klein-4b-Q4_0.gguf' },
    @{ Name = 'Qwen3-4B-Q4_K_M.gguf'; Url = 'https://huggingface.co/unsloth/Qwen3-4B-GGUF/resolve/main/Qwen3-4B-Q4_K_M.gguf' },
    @{ Name = 'flux2-vae.safetensors'; Url = 'https://huggingface.co/Comfy-Org/Flux-2-Klein-4B/resolve/main/split_files/vae/flux2-vae.safetensors' }
)
foreach ($file in $files) {
    $dest = Join-Path $dir $file.Name
    if (Test-Path $dest) { Write-Host "Already present: $($file.Name)"; continue }
    $partial = "$dest.partial"
    curl.exe --fail --location --retry 3 --output $partial $file.Url
    if ($LASTEXITCODE -ne 0) { throw "Download failed: $($file.Name)" }
    Move-Item -LiteralPath $partial -Destination $dest -Force
}
Write-Host 'Model files downloaded. Install the stable-diffusion.cpp Vulkan release in sd/ and Tesseract OCR, then dotnet run.'
