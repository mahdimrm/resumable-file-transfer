namespace Transfers.Uploads;

public sealed record AppendChunk(Guid Id, long Offset, long Length, string Sha256);
