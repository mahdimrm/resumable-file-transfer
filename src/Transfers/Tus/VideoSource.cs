using System.Text;
using tusdotnet.Stores;

namespace Transfers.Tus;

internal sealed class VideoSource(TusDiskStore store)
{
    public async Task<IResult> OpenAsync(Guid id, HttpResponse response, CancellationToken ct)
    {
        var key = id.ToString("N");
        var file = await store.GetFileAsync(key, ct);
        if (file is null) return Results.NotFound();

        var length = await store.GetUploadLengthAsync(key, ct);
        if (length is null || await store.GetUploadOffsetAsync(key, ct) != length)
            return Results.NotFound();

        var metadata = await file.GetMetadataAsync(ct);
        var mediaType = metadata.TryGetValue("filetype", out var value)
            ? value.GetString(Encoding.UTF8) : null;

        // A metadata value is a playback hint. Never reflect an arbitrary client MIME type.
        var contentType = mediaType is "video/mp4" or "video/webm" ? mediaType : "application/octet-stream";
        response.Headers.XContentTypeOptions = "nosniff";
        response.Headers.ContentSecurityPolicy = "sandbox";
        return Results.Stream(await file.GetContentAsync(ct), contentType, enableRangeProcessing: true);
    }
}
