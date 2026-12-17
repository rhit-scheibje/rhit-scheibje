using System.Diagnostics;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;

public sealed class UploadGuard
{
    private const int MaxBytes = 8 * 1024 * 1024;
    private const long MaxPixels = 16_000_000;
    private readonly string? tesseract;
    private readonly bool requireOcr;
    public UploadGuard(IConfiguration config)
    {
        requireOcr = string.Equals(config["OCR_REQUIRED"], "true", StringComparison.OrdinalIgnoreCase);
        var configured = config["TESSERACT_PATH"];
        tesseract = !string.IsNullOrWhiteSpace(configured) && File.Exists(configured)
            ? Path.GetFullPath(configured) : FindOnPath(OperatingSystem.IsWindows() ? "tesseract.exe" : "tesseract");
    }
    public string Status => tesseract is not null ? "enabled" : requireOcr ? "required-unavailable" : "preview-only-unavailable";

    private static string? FindOnPath(string name)
    {
        foreach (var directory in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
        {
            if (string.IsNullOrWhiteSpace(directory)) continue;
            var candidate = Path.Combine(directory.Trim('"'), name);
            if (File.Exists(candidate)) return Path.GetFullPath(candidate);
        }
        return null;
    }

    public async Task<Image<Rgba32>> DecodeAsync(IFormFile upload, CancellationToken ct)
    {
        if (upload.Length <= 0 || upload.Length > MaxBytes)
            throw new Rejected("Each image must be at most 8 MB.");
        try
        {
            using var stream = new MemoryStream((int)upload.Length);
            await upload.CopyToAsync(stream, ct);
            stream.Position = 0;
            IImageFormat format = await Image.DetectFormatAsync(stream, ct);
            if (format.Name is not ("JPEG" or "PNG"))
                throw new Rejected("Only genuine JPG and PNG images are allowed.");
            stream.Position = 0;
            var info = await Image.IdentifyAsync(stream, ct);
            if (info.Width < 32 || info.Height < 32 || (long)info.Width * info.Height > MaxPixels)
                throw new Rejected("Images must be at least 32 pixels per side and no more than 16 megapixels.");
            stream.Position = 0;
            // Only first frame, limit dimensions before decode. Rebuild from pixels to drop EXIF,
            // PNG text, filenames, embedded profiles, and other metadata.
            using var raw = await Image.LoadAsync<Rgba32>(new DecoderOptions { MaxFrames = 1 }, stream, ct);
            raw.Mutate(c => c.AutoOrient().Resize(new ResizeOptions
            {
                Size = new Size(1600, 1600), Mode = ResizeMode.Max
            }));
            var pixels = new Rgba32[raw.Width * raw.Height];
            raw.CopyPixelDataTo(pixels);
            return Image.LoadPixelData<Rgba32>(pixels, raw.Width, raw.Height);
        }
        catch (UnknownImageFormatException) { throw new Rejected("That file is not a supported image."); }
        catch (InvalidImageContentException) { throw new Rejected("That image is damaged or invalid."); }
    }

    public async Task CheckTextAsync(Image<Rgba32> image, string role, CancellationToken ct)
    {
        // No AI runs in this demo even if OCR isn't installed. For strict tests, set OCR_REQUIRED=true.
        if (tesseract is null)
        {
            if (requireOcr) throw new Rejected("Text screening is required but unavailable. Install Tesseract first.");
            return;
        }
        string file = Path.Combine(Path.GetTempPath(), $"interior-{Guid.NewGuid():N}.png");
        try
        {
            await image.SaveAsPngAsync(file, ct);
            var start = new ProcessStartInfo(tesseract)
            {
                UseShellExecute = false, RedirectStandardOutput = true,
                RedirectStandardError = true, CreateNoWindow = true
            };
            foreach (var a in new[] { file, "stdout", "-l", "eng", "--psm", "11" }) start.ArgumentList.Add(a);
            using var process = Process.Start(start) ?? throw new Rejected("Text screening could not start.");
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(20));
            var stdout = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var stderr = process.StandardError.ReadToEndAsync(timeout.Token);
            try { await process.WaitForExitAsync(timeout.Token); }
            catch (OperationCanceledException)
            {
                if (!process.HasExited) process.Kill(entireProcessTree: true);
                ct.ThrowIfCancellationRequested();
                throw new Rejected("Text screening timed out. Try a smaller image.");
            }
            string recognized = await stdout;
            await stderr;
            if (process.ExitCode != 0) throw new Rejected("Text screening failed. Check the Tesseract installation.");
            // Conservative policy: reject detected letters or numbers rather than trying to
            // identify malicious phrases. This can also reject ordinary product labels.
            if (recognized.Any(char.IsLetterOrDigit))
                throw new Rejected($"{role} image contains readable text. Crop or remove labels/instructions and try again.");
        }
        catch (System.ComponentModel.Win32Exception) { throw new Rejected("Text screening is unavailable."); }
        finally { try { File.Delete(file); } catch (IOException) { } }
    }
}
