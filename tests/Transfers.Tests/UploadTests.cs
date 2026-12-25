using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Transfers.Storage;
using Transfers.Uploads;
using Xunit;

namespace Transfers.Tests;

public sealed class UploadTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("transfers-");
    private readonly WebApplicationFactory<Program> _factory;
    private readonly HttpClient _client;

    public UploadTests()
    {
        _factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder => builder.UseSetting("UploadRoot", _root.FullName));
        _client = _factory.CreateClient();
    }

    [Fact]
    public async Task Only_a_verified_file_can_be_downloaded()
    {
        var path = await StartAsync("abcdef"u8.ToArray());
        var first = await PatchAsync(path, 0, "abc"u8.ToArray());
        Assert.Equal(3, (await first.Content.ReadFromJsonAsync<Upload>())!.Offset);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.GetAsync(path + "/content")).StatusCode);

        var last = await PatchAsync(path, 3, "def"u8.ToArray());
        Assert.True((await last.Content.ReadFromJsonAsync<Upload>())!.Complete);
        Assert.Equal("abcdef", await _client.GetStringAsync(path + "/content"));
        Assert.Equal(HttpStatusCode.Conflict, (await PatchAsync(path, 0, "abc"u8.ToArray())).StatusCode);
        using var request = new HttpRequestMessage(HttpMethod.Get, path + "/content");
        request.Headers.Range = new(2, 4);
        var range = await _client.SendAsync(request);
        Assert.Equal(HttpStatusCode.PartialContent, range.StatusCode);
        Assert.Equal("cde", await range.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task A_failed_chunk_does_not_move_the_offset()
    {
        var path = await StartAsync("hello"u8.ToArray());
        var bad = await PatchAsync(path, 0, "wrong"u8.ToArray(), new string('0', 64));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, bad.StatusCode);
        Assert.Equal(0, (await _client.GetFromJsonAsync<Upload>(path))!.Offset);
        Assert.Equal(HttpStatusCode.OK, (await PatchAsync(path, 0, "hello"u8.ToArray())).StatusCode);
        Assert.Equal("hello", await _client.GetStringAsync(path + "/content"));
    }

    [Fact]
    public async Task Valid_chunks_cannot_bypass_the_whole_file_digest()
    {
        var path = await StartAsync("1234"u8.ToArray());
        await PatchAsync(path, 0, "12"u8.ToArray());
        var result = await PatchAsync(path, 2, "56"u8.ToArray());
        Assert.Equal(HttpStatusCode.UnprocessableEntity, result.StatusCode);
        Assert.Equal(2, (await _client.GetFromJsonAsync<Upload>(path))!.Offset);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.GetAsync(path + "/content")).StatusCode);
    }

    [Fact]
    public async Task Only_one_request_can_commit_the_same_offset()
    {
        var path = await StartAsync("abcdef"u8.ToArray());
        var attempts = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => PatchAsync(path, 0, "abc"u8.ToArray())));
        Assert.Single(attempts, r => r.StatusCode == HttpStatusCode.OK);
        Assert.Equal(7, attempts.Count(r => r.StatusCode == HttpStatusCode.Conflict));
        Assert.Equal(3, (await _client.GetFromJsonAsync<Upload>(path))!.Offset);
    }

    [Fact]
    public async Task Restart_discards_uncommitted_bytes_after_a_truncated_request()
    {
        var path = await StartAsync("abcdef"u8.ToArray());
        await PatchAsync(path, 0, "abc"u8.ToArray());
        var current = (await _client.GetFromJsonAsync<Upload>(path))!;
        var store = new UploadStore(_root.FullName);
        var command = new AppendChunk(current.Id, 3, 3, Digest("def"u8.ToArray()));
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            store.AppendAsync(command, new MemoryStream("zz"u8.ToArray()), default));
        Assert.Equal(5, new FileInfo(store.DataPath(current.Id)).Length);

        var restarted = new UploadStore(_root.FullName);
        Assert.Equal(3, (await restarted.FindAsync(current.Id, default))!.Offset);
        await restarted.AppendAsync(command, new MemoryStream("def"u8.ToArray()), default);
        Assert.Equal("abcdef", await _client.GetStringAsync(path + "/content"));
    }

    [Fact]
    public async Task Independent_uploads_can_complete_in_parallel()
    {
        await Task.WhenAll(Enumerable.Range(0, 8).Select(async i =>
        {
            var data = Enumerable.Repeat((byte)i, 128 * 1024).ToArray();
            var path = await StartAsync(data);
            Assert.Equal(HttpStatusCode.OK, (await PatchAsync(path, 0, data)).StatusCode);
            Assert.Equal(data, await _client.GetByteArrayAsync(path + "/content"));
        }));
    }

    [Fact]
    public async Task Rejects_invalid_manifests_and_chunks_that_overrun_the_file()
    {
        var invalid = await _client.PostAsJsonAsync("/uploads", new StartUpload(0, "invalid"));
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        var path = await StartAsync([1]);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await PatchAsync(path, 0, [1, 2])).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await PatchAsync(path, 1, [1])).StatusCode);
    }

    private async Task<string> StartAsync(byte[] contents)
    {
        var response = await _client.PostAsJsonAsync("/uploads", new StartUpload(contents.Length, Digest(contents)));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return response.Headers.Location!.ToString();
    }

    private Task<HttpResponseMessage> PatchAsync(string path, long offset, byte[] bytes, string? digest = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Patch, path) { Content = new ByteArrayContent(bytes) };
        request.Headers.Add("Upload-Offset", offset.ToString());
        request.Headers.Add("Chunk-SHA256", digest ?? Digest(bytes));
        return _client.SendAsync(request);
    }

    private static string Digest(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));

    public void Dispose()
    {
        _client.Dispose();
        _factory.Dispose();
        _root.Delete(recursive: true);
    }
}
