using Transfers.Storage;
using Transfers.Uploads;

namespace Transfers.Api;

public static class UploadEndpoints
{
    public static void MapUploads(this WebApplication app)
    {
        var uploads = app.MapGroup("/uploads");
        uploads.MapPost("/", StartAsync);
        uploads.MapGet("/{id:guid}", StatusAsync);
        uploads.MapPatch("/{id:guid}", AppendAsync);
        uploads.MapGet("/{id:guid}/content", DownloadAsync);
    }

    private static async Task<IResult> StartAsync(StartUpload input, UploadStore store, CancellationToken ct)
    {
        if (input.Length is <= 0 or > Upload.MaxLength || !Upload.ValidDigest(input.Sha256))
            return Results.BadRequest("Expected 1 byte to 16 GiB and a hexadecimal SHA-256 digest.");

        var upload = await store.CreateAsync(input, ct);
        return Results.Created($"/uploads/{upload.Id}", upload);
    }

    private static async Task<IResult> StatusAsync(Guid id, UploadStore store, CancellationToken ct)
    {
        var upload = await store.FindAsync(id, ct);
        return upload is null ? Results.NotFound() : Results.Ok(upload);
    }

    private static async Task<IResult> AppendAsync(Guid id, HttpRequest request, UploadStore store, CancellationToken ct)
    {
        var digest = request.Headers["Chunk-SHA256"].ToString();
        if (!long.TryParse(request.Headers["Upload-Offset"], out var offset) || offset < 0 || !Upload.ValidDigest(digest))
            return Results.BadRequest("Expected Upload-Offset and Chunk-SHA256 headers.");
        if (request.ContentLength is not long length) return Results.StatusCode(411);
        if (length is <= 0 or > Upload.MaxChunk) return Results.StatusCode(413);

        try
        {
            var command = new AppendChunk(id, offset, length, digest);
            var result = await store.AppendAsync(command, request.Body, ct);
            if (result is null) return Results.NotFound();
            return result.Accepted ? Results.Ok(result.State) : Results.Conflict(result.State);
        }
        catch (InvalidDataException ex)
        {
            return Results.UnprocessableEntity(ex.Message);
        }
    }

    private static async Task<IResult> DownloadAsync(Guid id, UploadStore store, CancellationToken ct)
    {
        var upload = await store.FindAsync(id, ct);
        return upload is { Complete: true }
            ? Results.File(store.DataPath(id), "application/octet-stream", enableRangeProcessing: true)
            : Results.NotFound();
    }
}
