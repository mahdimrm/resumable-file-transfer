using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

namespace Transfers.Tests;

public sealed class TusProtocolTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("video-ingest-");
    private readonly WebApplicationFactory<Program> _factory;
    private readonly HttpClient _client;

    public TusProtocolTests()
    {
        _factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder => builder.UseSetting("UploadRoot", _root.FullName));
        _client = _factory.CreateClient();
        _client.DefaultRequestHeaders.Add("Tus-Resumable", "1.0.0");
    }

    [Fact]
    public async Task Discovery_reports_a_supported_version_and_extensions()
    {
        _client.DefaultRequestHeaders.Clear();
        var response = await _client.SendAsync(new HttpRequestMessage(HttpMethod.Options, "/tus"));
        response.EnsureSuccessStatusCode();
        Assert.Contains("1.0.0", response.Headers.GetValues("Tus-Version"));
        var extensions = string.Join(",", response.Headers.GetValues("Tus-Extension"));
        Assert.Contains("creation", extensions);
        Assert.Contains("checksum", extensions);
    }

    [Fact]
    public async Task Unknown_protocol_version_is_rejected_before_creation()
    {
        _client.DefaultRequestHeaders.Clear();
        _client.DefaultRequestHeaders.Add("Tus-Resumable", "9.0.0");
        var result = await CreateAsync(4);
        Assert.Equal(HttpStatusCode.PreconditionFailed, result.StatusCode);
        Assert.Contains("1.0.0", result.Headers.GetValues("Tus-Version"));
    }

    [Fact]
    public async Task Over_limit_creation_is_rejected()
    {
        var result = await CreateAsync(16L * 1024 * 1024 * 1024 + 1);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, result.StatusCode);
    }

    [Fact]
    public async Task A_stale_offset_cannot_overwrite_committed_bytes()
    {
        var path = await StartAsync(4);
        Assert.Equal(HttpStatusCode.NoContent, (await PatchAsync(path, 0, [1, 2])).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await PatchAsync(path, 0, [9, 9])).StatusCode);
        var head = await _client.SendAsync(new HttpRequestMessage(HttpMethod.Head, path));
        head.EnsureSuccessStatusCode();
        Assert.True(head.Headers.CacheControl?.NoStore);
        Assert.Equal("2", head.Headers.GetValues("Upload-Offset").Single());
        Assert.Equal("4", head.Headers.GetValues("Upload-Length").Single());
        Assert.Equal(HttpStatusCode.NoContent, (await PatchAsync(path, 2, [3, 4])).StatusCode);
        var result = await _client.GetAsync(SourceUrl(path));
        Assert.Equal("application/octet-stream", result.Content.Headers.ContentType?.MediaType);
        Assert.Equal(new byte[] { 1, 2, 3, 4 }, await result.Content.ReadAsByteArrayAsync());
    }

    [Fact]
    public async Task Bad_checksum_leaves_the_previous_offset_available_for_retry()
    {
        var path = await StartAsync(4);
        await PatchAsync(path, 0, [1, 2]);
        var invalid = await PatchAsync(path, 2, [3, 4], new byte[20]);
        Assert.Equal(460, (int)invalid.StatusCode);
        var head = await _client.SendAsync(new HttpRequestMessage(HttpMethod.Head, path));
        Assert.Equal("2", head.Headers.GetValues("Upload-Offset").Single());
        var valid = await PatchAsync(path, 2, [3, 4], SHA1.HashData(new byte[] { 3, 4 }));
        Assert.Equal(HttpStatusCode.NoContent, valid.StatusCode);
    }

    private Task<HttpResponseMessage> CreateAsync(long size)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/tus");
        request.Headers.Add("Upload-Length", size.ToString());
        request.Headers.Add("Upload-Metadata", "filetype dGV4dC9odG1s");
        return _client.SendAsync(request);
    }

    private async Task<Uri> StartAsync(int size)
    {
        var response = await CreateAsync(size);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return response.Headers.Location!;
    }

    private static string SourceUrl(Uri location) => $"/videos/{location.ToString().Split('/')[^1]}/source";

    private Task<HttpResponseMessage> PatchAsync(Uri path, long offset, byte[] bytes, byte[]? checksum = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Patch, path) { Content = new ByteArrayContent(bytes) };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/offset+octet-stream");
        request.Headers.Add("Upload-Offset", offset.ToString());
        if (checksum is not null) request.Headers.Add("Upload-Checksum", $"sha1 {Convert.ToBase64String(checksum)}");
        return _client.SendAsync(request);
    }

    public void Dispose()
    {
        _client.Dispose();
        _factory.Dispose();
        _root.Delete(recursive: true);
    }
}
