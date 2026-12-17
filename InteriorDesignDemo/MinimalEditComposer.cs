using System.Diagnostics;

// First locate the selected category automatically, rejecting uncertain masks.
// Then generate a candidate edit. The final image is the original room with ONLY
// pixels inside the conservative mask replaced/feathered. Never return the full candidate.
public sealed class MinimalEditComposer : IImageComposer
{
    private readonly LocalFluxComposer editor;
    private readonly string python, script, segmentationModel;
    private readonly ILogger<MinimalEditComposer> logger;

    public MinimalEditComposer(LocalFluxComposer editor, IWebHostEnvironment env,
        IConfiguration config, ILogger<MinimalEditComposer> logger)
    {
        this.editor = editor;
        this.logger = logger;
        python = config["SEGMENT_PYTHON"] ?? (OperatingSystem.IsWindows() ? "python.exe" : "python3");
        script = Path.Combine(env.ContentRootPath, "minimal_edit.py");
        segmentationModel = Path.GetFullPath(config["SEGMENT_MODEL"] ?? Path.Combine(env.ContentRootPath, "models", "clipseg"), env.ContentRootPath);
    }
    public bool IsReady => editor.IsReady && File.Exists(script)
        && File.Exists(Path.Combine(segmentationModel,"model.safetensors"))
        && File.Exists(Path.Combine(segmentationModel,"config.json"));

    public async Task<byte[]> ComposeAsync(EditRequest request, CancellationToken ct)
    {
        if (!IsReady) throw new Rejected("Local model or segmentation setup is missing.");
        string? category = EditPolicy.Categories.FirstOrDefault(kv => kv.Value == request.Rule).Key;
        if (category is null) throw new Rejected("Unsupported edit category.");
        string folder = Path.Combine(Path.GetTempPath(), "interior-mask-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            string original = Path.Combine(folder,"original.png"), mask = Path.Combine(folder,"mask.png"),
                candidate = Path.Combine(folder,"candidate.png"), result = Path.Combine(folder,"result.png");
            await File.WriteAllBytesAsync(original,request.Room.Png,ct);

            // Do this BEFORE inference: if the selected feature cannot be located,
            // never send images to the generative model.
            await RunAsync(new[] {"segment", "--room", original, "--mask",mask,
                "--category",category, "--model",segmentationModel},ct);
            if (!File.Exists(mask)) throw new Rejected("No confident edit region was found.");

            byte[] rendered = await editor.ComposeAsync(request,ct);
            await File.WriteAllBytesAsync(candidate,rendered,ct);
            await RunAsync(new[] {"composite", "--room",original,"--mask",mask,
                "--candidate",candidate,"--output",result,"--category",category},ct);
            if (!File.Exists(result)) throw new Rejected("Could not verify a localized edit.");
            if (new FileInfo(result).Length > 80 * 1024 * 1024)
                throw new Rejected("Output is too large.");
            return await File.ReadAllBytesAsync(result,ct);
        }
        finally { try { Directory.Delete(folder,true); } catch(IOException){} catch(UnauthorizedAccessException){} }
    }

    private async Task RunAsync(string[] args,CancellationToken ct)
    {
        var start = new ProcessStartInfo(python) { UseShellExecute=false, CreateNoWindow=true,
            RedirectStandardOutput=true, RedirectStandardError=true, WorkingDirectory=Path.GetDirectoryName(script)! };
        start.ArgumentList.Add(script);
        foreach(var a in args) start.ArgumentList.Add(a);
        Process process;
        try { process = Process.Start(start) ?? throw new Rejected("Python segmentation helper could not start."); }
        catch(System.ComponentModel.Win32Exception) { throw new Rejected("Python is unavailable. Run setup-segmentation.ps1 and set SEGMENT_PYTHON to your Python executable."); }
        using(process)
        using(var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            timeout.CancelAfter(TimeSpan.FromMinutes(8));
            var stdout=process.StandardOutput.ReadToEndAsync(timeout.Token);
            var stderr=process.StandardError.ReadToEndAsync(timeout.Token);
            try { await process.WaitForExitAsync(timeout.Token); } catch(OperationCanceledException)
            {
                if(!process.HasExited) process.Kill(entireProcessTree:true);
                ct.ThrowIfCancellationRequested();
                throw new Rejected("Automatic image segmentation timed out.");
            }
            string msg=await stdout;
            await stderr;
            if(process.ExitCode != 0)
            {
                // Never expose raw model logs or internal file paths to the client.
                logger.LogWarning("Minimal edit helper returned {Code}",process.ExitCode);
                if(process.ExitCode==3) throw new Rejected("The selected feature could not be isolated confidently. Use a clearer room photo or a different category.");
                if(process.ExitCode==4) throw new Rejected("The AI edit could not be aligned safely with the original photo.");
                throw new Rejected("Automatic edit helper failed. Check Python and run setup-segmentation.ps1.");
            }
        }
    }
}
