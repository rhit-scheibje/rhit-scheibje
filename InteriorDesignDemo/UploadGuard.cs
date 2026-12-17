using System.Diagnostics;
using SkiaSharp;

public sealed class UploadGuard
{
    private const int MaxBytes = 8 * 1024 * 1024;
    private const long MaxPixels = 16_000_000;
    private readonly string? tesseract;

    public UploadGuard(IConfiguration config)
    {
        var configured = config["TESSERACT_PATH"];
        tesseract = !string.IsNullOrWhiteSpace(configured) && File.Exists(configured)
            ? Path.GetFullPath(configured)
            : FindOnPath(OperatingSystem.IsWindows() ? "tesseract.exe" : "tesseract");
        if (tesseract is null && OperatingSystem.IsWindows())
        {
            string standard = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Tesseract-OCR", "tesseract.exe");
            if (File.Exists(standard)) tesseract = standard;
        }
    }
    public bool IsReady => tesseract is not null;
    public string Status => IsReady ? "enabled" : "required-unavailable";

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
    public async Task<CleanImage> DecodeAsync(IFormFile upload, CancellationToken ct, bool preserveResolution = false)
    {
        if (upload.Length <= 0 || upload.Length > MaxBytes)
            throw new Rejected("Each image must be at most 8 MB.");
        using var stream = new MemoryStream((int)upload.Length);
        await upload.CopyToAsync(stream, ct);
        return Normalize(stream.ToArray(), preserveResolution ? int.MaxValue : 960);
    }

    public static CleanImage Normalize(byte[] encoded, int maxSide = 960)
    {
        using var input = new MemoryStream(encoded, writable:false);
        using var codec = SKCodec.Create(input) ?? throw new Rejected("That file is not a supported image.");
        if (codec.EncodedFormat is not (SKEncodedImageFormat.Jpeg or SKEncodedImageFormat.Png))
            throw new Rejected("Only genuine JPG and PNG images are allowed.");
        int w = codec.Info.Width, h = codec.Info.Height;
        if (w < 32 || h < 32 || (long)w * h > MaxPixels)
            throw new Rejected("Images must be at least 32 pixels per side and no more than 16 megapixels.");
        if (codec.FrameCount > 1) throw new Rejected("Animated images are not supported.");
        using var decoded = new SKBitmap(new SKImageInfo(w, h, SKColorType.Rgba8888, SKAlphaType.Premul));
        if (codec.GetPixels(decoded.Info, decoded.GetPixels()) != SKCodecResult.Success)
            throw new Rejected("That image is damaged or invalid.");
        // Apply EXIF orientation then re-encode pixels only, stripping metadata.
        var origin = codec.EncodedOrigin;
        bool swap = origin is SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop or SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom;
        using var oriented = new SKBitmap(swap ? h : w, swap ? w : h);
        using (var canvas = new SKCanvas(oriented))
        {
            canvas.Clear(SKColors.White);
            var m = origin switch
            {
                SKEncodedOrigin.TopRight => Matrix(-1,0,w,0,1,0),
                SKEncodedOrigin.BottomRight => Matrix(-1,0,w,0,-1,h),
                SKEncodedOrigin.BottomLeft => Matrix(1,0,0,0,-1,h),
                SKEncodedOrigin.LeftTop => Matrix(0,1,0,1,0,0),
                SKEncodedOrigin.RightTop => Matrix(0,-1,h,1,0,0),
                SKEncodedOrigin.RightBottom => Matrix(0,-1,h,-1,0,w),
                SKEncodedOrigin.LeftBottom => Matrix(0,1,0,-1,0,w),
                _ => SKMatrix.Identity
            };
            canvas.SetMatrix(m);
            canvas.DrawBitmap(decoded, 0, 0);
        }
        double scale = Math.Min(1, (double)maxSide / Math.Max(oriented.Width, oriented.Height));
        int outW = Math.Max(1,(int)Math.Round(oriented.Width*scale)), outH = Math.Max(1,(int)Math.Round(oriented.Height*scale));
        if (outW == oriented.Width && outH == oriented.Height)
        {
            using var originalPixels = SKImage.FromBitmap(oriented);
            using var fullPng = originalPixels.Encode(SKEncodedImageFormat.Png, 100) ?? throw new Rejected("Could not normalize image.");
            return new CleanImage(fullPng.ToArray(), outW, outH);
        }
        using var normalized = new SKBitmap(outW, outH);
        using (var canvas = new SKCanvas(normalized))
        {
            canvas.Clear(SKColors.White);
            using var img = SKImage.FromBitmap(oriented);
            canvas.DrawImage(img, new SKRect(0, 0, oriented.Width, oriented.Height), new SKRect(0, 0, outW, outH), new SKSamplingOptions(SKFilterMode.Linear), null);
        }
        using var image = SKImage.FromBitmap(normalized);
        using var png = image.Encode(SKEncodedImageFormat.Png, 100) ?? throw new Rejected("Could not normalize image.");
        return new CleanImage(png.ToArray(), outW, outH);
    }
    private static SKMatrix Matrix(float a,float b,float c,float d,float e,float f) =>
        new() {ScaleX=a,SkewX=b,TransX=c,SkewY=d,ScaleY=e,TransY=f,Persp2=1};

    public async Task CheckTextAsync(CleanImage image, string role, CancellationToken ct)
    {
        if (tesseract is null) throw new Rejected("Text screening is unavailable.");
        string file = Path.Combine(Path.GetTempPath(), $"interior-ocr-{Guid.NewGuid():N}.png");
        try
        {
            await File.WriteAllBytesAsync(file, image.Png, ct);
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
                if (!process.HasExited) process.Kill(entireProcessTree:true);
                ct.ThrowIfCancellationRequested();
                throw new Rejected("Text screening timed out.");
            }
            string recognized = await stdout;
            await stderr;
            if (process.ExitCode != 0) throw new Rejected("Text screening failed. Check the Tesseract installation.");
            if (recognized.Any(char.IsLetterOrDigit))
                throw new Rejected($"{role} image contains readable text. Use an image without visible labels or instructions.");
        }
        catch (System.ComponentModel.Win32Exception) { throw new Rejected("Text screening is unavailable."); }
        finally { try { File.Delete(file); } catch (IOException) { } }
    }
}
