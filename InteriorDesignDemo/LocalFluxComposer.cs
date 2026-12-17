using System.Diagnostics;

// Uses a local trusted FLUX.2 Klein 4B distilled model; no network or paid API at inference.
public sealed class LocalFluxComposer : IImageComposer
{
    private readonly string executable, model, encoder, vae;
    private readonly ILogger<LocalFluxComposer> logger;

    public LocalFluxComposer(IWebHostEnvironment env, IConfiguration config, ILogger<LocalFluxComposer> logger)
    {
        this.logger = logger;
        string PathFor(string key, string relative) => Path.GetFullPath(config[key] ?? Path.Combine(env.ContentRootPath, relative), env.ContentRootPath);
        executable = PathFor("FLUX_CLI", Path.Combine("sd", OperatingSystem.IsWindows() ? "sd-cli.exe" : "sd-cli"));
        model = PathFor("FLUX_MODEL", Path.Combine("models", "flux-2-klein-4b-Q4_0.gguf"));
        encoder = PathFor("FLUX_ENCODER", Path.Combine("models", "Qwen3-4B-Q4_K_M.gguf"));
        vae = PathFor("FLUX_VAE", Path.Combine("models", "flux2-vae.safetensors"));
    }

    public bool IsReady => new[] { executable, model, encoder, vae }.All(File.Exists);

    public async Task<byte[]> ComposeAsync(EditRequest request, CancellationToken ct)
    {
        if (!IsReady) throw new Rejected("Local model files or engine are missing.");
        string folder = Path.Combine(Path.GetTempPath(), "interior-ai-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            string room = Path.Combine(folder, "room.png"), reference = Path.Combine(folder, "reference.png"), output = Path.Combine(folder, "result.png");
            var reducedRoom = UploadGuard.Normalize(request.Room.Png, 960);
            await File.WriteAllBytesAsync(room, reducedRoom.Png, ct);
            await File.WriteAllBytesAsync(reference, request.Reference.Png, ct);
            // Keep the original aspect ratio at a modest resolution, rounded for the model.
            double scale = 640.0 / Math.Max(request.Room.Width, request.Room.Height);
            int Round(int v) => Math.Max(128, (int)Math.Round(v * scale / 32) * 32);
            var start = new ProcessStartInfo(executable)
            {
                UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
                CreateNoWindow = true, WorkingDirectory = Path.GetDirectoryName(executable)!
            };
            foreach (var arg in new[] {
                "--diffusion-model", model, "--llm", encoder, "--vae", vae,
                "-r", room, "-r", reference, "-p", request.ServerPrompt,
                "--width", Round(request.Room.Width).ToString(), "--height", Round(request.Room.Height).ToString(),
                "--steps", "4", "--cfg-scale", "1.0", "--sampling-method", "euler",
                "--offload-to-cpu", "-o", output
            }) start.ArgumentList.Add(arg);
            using var process = Process.Start(start) ?? throw new Rejected("Could not start local inference.");
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromMinutes(15));
            // Drain both pipes without retaining the model's full verbose log in memory.
            var stdout = process.StandardOutput.BaseStream.CopyToAsync(Stream.Null, timeout.Token);
            var stderr = process.StandardError.BaseStream.CopyToAsync(Stream.Null, timeout.Token);
            try
            {
                await process.WaitForExitAsync(timeout.Token);
                await Task.WhenAll(stdout, stderr);
            }
            catch (OperationCanceledException)
            {
                if (!process.HasExited) process.Kill(entireProcessTree: true);
                ct.ThrowIfCancellationRequested();
                throw new Rejected("The local model timed out. A faster GPU or more memory may be needed.");
            }
            if (process.ExitCode != 0 || !File.Exists(output))
            {
                logger.LogWarning("Local inference exited with {Code}", process.ExitCode);
                throw new Rejected("Local inference failed (exit code " + process.ExitCode + "). Check the Vulkan build and model files; your GPU may not support this workload.");
            }
            if (new FileInfo(output).Length > 16 * 1024 * 1024)
                throw new Rejected("Generated image exceeded the size limit.");
            return await File.ReadAllBytesAsync(output, ct);
        }
        finally { try { Directory.Delete(folder, recursive:true); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
    }
}
