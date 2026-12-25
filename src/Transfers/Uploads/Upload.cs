namespace Transfers.Uploads;

public sealed record Upload(Guid Id, long Length, string Sha256, long Offset)
{
    public const long MaxLength = 16L * 1024 * 1024 * 1024;
    public const int MaxChunk = 8 * 1024 * 1024;

    public bool Complete => Offset == Length;
    public static bool ValidDigest(string? text) => text is { Length: 64 } && text.All(char.IsAsciiHexDigit);
}
