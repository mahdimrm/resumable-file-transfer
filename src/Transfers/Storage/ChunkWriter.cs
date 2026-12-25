using System.Buffers;
using System.Security.Cryptography;

namespace Transfers.Storage;

internal static class ChunkWriter
{
    internal const int BufferSize = 64 * 1024;

    internal static async Task WriteAsync(Stream input, Stream output, long remaining, string digest, CancellationToken ct)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
        try
        {
            while (remaining > 0)
            {
                int read = await input.ReadAsync(buffer.AsMemory(0, (int)Math.Min(BufferSize, remaining)), ct);
                if (read == 0) throw new InvalidDataException("Truncated chunk.");
                hash.AppendData(buffer, 0, read);
                await output.WriteAsync(buffer.AsMemory(0, read), ct);
                remaining -= read;
            }
            if (!hash.GetHashAndReset().SequenceEqual(Convert.FromHexString(digest)))
                throw new InvalidDataException("Chunk SHA-256 mismatch. Retry from the last committed offset.");
        }
        finally { ArrayPool<byte>.Shared.Return(buffer, clearArray: true); }
    }
}
