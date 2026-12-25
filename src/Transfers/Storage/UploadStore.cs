using System.Security.Cryptography;
using System.Text.Json;
using Transfers.Uploads;

namespace Transfers.Storage;

public sealed class UploadStore
{
    private readonly string _root;
    // Bounded lock count. Collisions serialize otherwise unrelated uploads.
    private readonly SemaphoreSlim[] _locks = Enumerable.Range(0, 256).Select(_ => new SemaphoreSlim(1)).ToArray();

    public UploadStore(string root) => _root = Directory.CreateDirectory(root).FullName;
    public string DataPath(Guid id) => Path.Combine(_root, $"{id:N}.bin");
    private string Manifest(Guid id) => Path.Combine(_root, $"{id:N}.json");

    public async Task<Upload> CreateAsync(StartUpload input, CancellationToken ct)
    {
        var state = new Upload(Guid.NewGuid(), input.Length, input.Sha256, 0);
        await CommitAsync(state, ct);
        return state;
    }

    public async Task<Upload?> FindAsync(Guid id, CancellationToken ct)
    {
        try
        {
            await using var file = new FileStream(Manifest(id), FileMode.Open, FileAccess.Read,
                FileShare.Read | FileShare.Delete, 4096, useAsync: true);
            return await JsonSerializer.DeserializeAsync<Upload>(file, cancellationToken: ct)
                ?? throw new IOException("Empty upload manifest.");
        }
        catch (FileNotFoundException) { return null; }
    }

    private async Task CommitAsync(Upload state, CancellationToken ct)
    {
        var target = Manifest(state.Id);
        var temp = target + ".tmp";
        await using (var file = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None, 4096, true))
        {
            await JsonSerializer.SerializeAsync(file, state, cancellationToken: ct);
            file.Flush(flushToDisk: true);
        }
        File.Move(temp, target, overwrite: true);
    }

    public async Task<AppendResult?> AppendAsync(AppendChunk command, Stream body, CancellationToken ct)
    {
        var (id, offset, length, digest) = command;
        var gate = _locks[(byte)id.GetHashCode()];
        await gate.WaitAsync(ct);
        try
        {
            var current = await FindAsync(id, ct);
            if (current is null) return null;
            if (current.Complete || current.Offset != offset) return new AppendResult(false, current);
            if (length <= 0 || length > Upload.MaxChunk || length > current.Length - offset)
                throw new InvalidDataException("Chunk exceeds the remaining length or chunk limit.");

            var next = current with { Offset = offset + length };
            await using (var file = new FileStream(DataPath(id), FileMode.OpenOrCreate,
                FileAccess.ReadWrite, FileShare.None, ChunkWriter.BufferSize, useAsync: true))
            {
                // A crash can leave extra bytes. Only the manifest defines the committed prefix.
                if (file.Length < offset) throw new IOException("Previously committed bytes are missing.");
                file.SetLength(offset);
                file.Position = offset;
                await ChunkWriter.WriteAsync(body, file, length, digest, ct);
                file.Flush(flushToDisk: true);
                if (next.Complete)
                {
                    file.Position = 0;
                    var actual = await SHA256.HashDataAsync(file, ct);
                    if (!actual.SequenceEqual(Convert.FromHexString(current.Sha256)))
                        throw new InvalidDataException("File SHA-256 mismatch. Verify the source and start a new upload.");
                }
            }

            // Close the data file before publishing the new offset to readers.
            await CommitAsync(next, ct);
            return new AppendResult(true, next);
        }
        finally { gate.Release(); }
    }
}
