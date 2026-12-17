using System.Globalization;
using Microsoft.AspNetCore.Http.Features;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.UseUrls("http://127.0.0.1:5080");
builder.WebHost.ConfigureKestrel(k => k.Limits.MaxRequestBodySize = 17 * 1024 * 1024);
builder.Services.Configure<FormOptions>(o =>
{
    o.MultipartBodyLengthLimit = 8 * 1024 * 1024;
    o.ValueCountLimit = 8;
    o.ValueLengthLimit = 64;
    o.MultipartHeadersLengthLimit = 8192;
});
builder.Services.AddSingleton<UploadGuard>();
builder.Services.AddSingleton<IImageComposer, MaterialPreviewComposer>();
var app = builder.Build();
app.UseDefaultFiles();
app.UseStaticFiles();
var gate = new SemaphoreSlim(1, 1);

app.MapGet("/api/config", (UploadGuard guard) => Results.Ok(new
{
    categories = EditPolicy.Categories.Select(c => new { id = c.Key, label = c.Value.Label }),
    mode = "local-preview",
    ocr = guard.Status
}));

app.MapPost("/api/combine", async (HttpRequest request, UploadGuard guard, IImageComposer composer, CancellationToken ct) =>
{
    // This is a loopback-only demo; custom header prevents cross-origin form posts.
    // It is not a replacement for production authentication / CSRF protection.
    if (request.Headers["X-Interior-Demo"] != "1")
        return Results.Json(new { error = "Invalid demo request." }, statusCode: 403);
    if (!request.HasFormContentType || !request.ContentType!.StartsWith("multipart/form-data", StringComparison.OrdinalIgnoreCase))
        return Results.BadRequest(new { error = "Two image uploads are required." });
    if (!await gate.WaitAsync(0, ct))
        return Results.Json(new { error = "A preview is already running. Try again shortly." }, statusCode: 429);
    try
    {
        var form = await request.ReadFormAsync(ct);
        var allowed = new HashSet<string>(StringComparer.Ordinal) { "category", "x", "y", "w", "h" };
        if (form.Keys.Any(k => !allowed.Contains(k)) || allowed.Any(k => form[k].Count != 1)
            || form.Files.Count != 2 || form.Files.Count(f => f.Name == "room") != 1
            || form.Files.Count(f => f.Name == "reference") != 1)
            throw new Rejected("Only a room, a reference, a supported category and an edit region are accepted.");

        string category = form["category"].ToString();
        if (!EditPolicy.Categories.TryGetValue(category, out var rule))
            throw new Rejected("That edit category is not supported.");

        double Number(string key) => double.TryParse(form[key], NumberStyles.Float,
            CultureInfo.InvariantCulture, out var n) && double.IsFinite(n) ? n : throw new Rejected("Invalid edit region.");
        var region = new EditRegion(Number("x"), Number("y"), Number("w"), Number("h"));
        region.Validate();

        using var room = await guard.DecodeAsync(form.Files.GetFile("room")!, ct);
        using var reference = await guard.DecodeAsync(form.Files.GetFile("reference")!, ct);
        await guard.CheckTextAsync(room, "Room", ct);
        await guard.CheckTextAsync(reference, "Reference", ct);

        var prompt = EditPolicy.BuildPrompt(rule);
        using var result = await composer.ComposeAsync(new EditRequest(room, reference, rule, region, prompt), ct);
        using var output = new MemoryStream();
        await result.SaveAsPngAsync(output, ct);
        return Results.File(output.ToArray(), "image/png");
    }
    catch (Rejected e) { return Results.BadRequest(new { error = e.Message }); }
    catch (InvalidDataException) { return Results.BadRequest(new { error = "Invalid or oversized upload." }); }
    catch (BadHttpRequestException) { return Results.BadRequest(new { error = "Invalid or oversized upload." }); }
    catch (OperationCanceledException) when (ct.IsCancellationRequested) { return Results.StatusCode(499); }
    catch (Exception e) {
        app.Logger.LogWarning("Preview failed: {Type}", e.GetType().Name);
        return Results.Json(new { error = "Preview could not be completed. Check the files and server log." }, statusCode: 500);
    }
    finally { gate.Release(); }
});

app.Run();
