using Microsoft.AspNetCore.Http.Features;

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.UseUrls("http://127.0.0.1:5080");
builder.WebHost.ConfigureKestrel(k => k.Limits.MaxRequestBodySize = 17 * 1024 * 1024);
builder.Services.Configure<FormOptions>(o =>
{
    o.MultipartBodyLengthLimit = 8 * 1024 * 1024;
    o.ValueCountLimit = 4;
    o.ValueLengthLimit = 64;
    o.MultipartHeadersLengthLimit = 8192;
});
builder.Services.AddSingleton<UploadGuard>();
builder.Services.AddSingleton<LocalFluxComposer>();
builder.Services.AddSingleton<IImageComposer, MinimalEditComposer>();
var app = builder.Build();
app.UseDefaultFiles();
app.UseStaticFiles();
var gate = new SemaphoreSlim(1, 1);

app.MapGet("/api/config", (UploadGuard guard, IImageComposer composer) => Results.Ok(new
{
    categories = EditPolicy.Categories.Select(c => new { id = c.Key, label = c.Value.Label }),
    mode = "local-ai",
    ocr = guard.Status,
    modelReady = composer.IsReady
}));

app.MapPost("/api/combine", async (HttpRequest request, UploadGuard guard, IImageComposer composer, CancellationToken ct) =>
{
    if (request.Headers["X-Interior-Demo"] != "1")
        return Results.Json(new { error = "Invalid demo request." }, statusCode: 403);
    if (!request.HasFormContentType || !request.ContentType!.StartsWith("multipart/form-data", StringComparison.OrdinalIgnoreCase))
        return Results.BadRequest(new { error = "Two image uploads are required." });
    if (!await gate.WaitAsync(0, ct))
        return Results.Json(new { error = "An edit is already running. Try again shortly." }, statusCode: 429);
    try
    {
        var form = await request.ReadFormAsync(ct);
        // No prompt, mask/rectangle, arbitrary category, model, URL or extra fields.
        if (form.Count != 1 || form.Keys.Any(k => k != "category") || form["category"].Count != 1
            || form.Files.Count != 2 || form.Files.Count(f => f.Name == "room") != 1
            || form.Files.Count(f => f.Name == "reference") != 1)
            throw new Rejected("Only a room, a reference and a supported category are accepted.");
        if (!EditPolicy.Categories.TryGetValue(form["category"].ToString(), out var rule))
            throw new Rejected("That edit category is not supported.");

        var room = await guard.DecodeAsync(form.Files.GetFile("room")!, ct, preserveResolution:true);
        var reference = await guard.DecodeAsync(form.Files.GetFile("reference")!, ct);
        if (!guard.IsReady)
            return Results.Json(new { error = "Install Tesseract OCR and configure TESSERACT_PATH (see README). Text screening is required for AI editing." }, statusCode: 503);
        if (!composer.IsReady)
            return Results.Json(new { error = "Local AI or segmentation setup is missing. Run setup-model.ps1 and setup-segmentation.ps1, extract sd-cli.exe to sd/, then reload." }, statusCode: 503);
        await guard.CheckTextAsync(room, "Room", ct);
        await guard.CheckTextAsync(reference, "Reference", ct);
        byte[] generated = await composer.ComposeAsync(new EditRequest(room, reference, rule, EditPolicy.BuildPrompt(rule)), ct);
        // MinimalEditComposer returns a fresh PNG at the original room dimensions.
        // Avoid resizing/re-encoding it; this preserves every pixel outside the mask.
        var output = new CleanImage(generated, room.Width, room.Height);
        await guard.CheckTextAsync(output, "Generated", ct);
        // OCR is only a partial defense. Production needs independent image/content moderation
        // and semantic validation of the requested edit BEFORE returning this result.
        return Results.File(output.Png, "image/png");
    }
    catch (Rejected e) { return Results.BadRequest(new { error = e.Message }); }
    catch (InvalidDataException) { return Results.BadRequest(new { error = "Invalid or oversized upload." }); }
    catch (BadHttpRequestException) { return Results.BadRequest(new { error = "Invalid or oversized upload." }); }
    catch (OperationCanceledException) when (ct.IsCancellationRequested) { return Results.StatusCode(499); }
    catch (Exception e)
    {
        app.Logger.LogWarning("Edit failed: {Type}", e.GetType().Name);
        return Results.Json(new { error = "The local editor failed. Check local engine, VRAM, RAM and server logs." }, statusCode: 500);
    }
    finally { gate.Release(); }
});
app.Run();
