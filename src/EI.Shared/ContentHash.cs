using System.Security.Cryptography;

namespace EI.Shared;

public static class ContentHash
{
    // Canonical lowercase SHA-256 of the exact supplied bytes.
    // No file or network I/O.
    public static string Sha256(ReadOnlySpan<byte> bytes) =>
        Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
}
