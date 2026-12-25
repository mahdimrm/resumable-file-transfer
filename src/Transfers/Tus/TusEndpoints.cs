using Transfers.Uploads;
using tusdotnet;
using tusdotnet.Models;
using tusdotnet.Stores;

namespace Transfers.Tus;

public static class TusEndpoints
{
    public static void MapVideoIngest(this WebApplication app, string root)
    {
        var directory = Directory.CreateDirectory(Path.Combine(root, "tus"));
        var store = new TusDiskStore(directory.FullName);

        app.MapTus("/tus", _ => Task.FromResult(new DefaultTusConfiguration
        {
            Store = store,
            MaxAllowedUploadSizeInBytesLong = Upload.MaxLength,
            AllowedExtensions = new TusExtensions(TusExtensions.Creation, TusExtensions.Checksum)
        }));

        var sources = new VideoSource(store);
        app.MapGet("/videos/{id:guid}/source", sources.OpenAsync);
    }
}
