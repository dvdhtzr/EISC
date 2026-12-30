namespace EI.Blobs;

/// <summary>The document types EISC accepts, decided by the file itself.</summary>
public static class DocumentMedia
{
    public static string Detect(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length is < 1 or > LocalBlobStore.MaximumBytes)
            throw new InvalidDataException("Document exceeds the allowed size.");

        if (bytes.StartsWith("%PDF-"u8)) return "application/pdf";
        if (bytes.StartsWith((ReadOnlySpan<byte>)[137, 80, 78, 71, 13, 10, 26, 10])) return "image/png";
        if (bytes.StartsWith((ReadOnlySpan<byte>)[255, 216, 255])) return "image/jpeg";

        throw new InvalidDataException("Unsupported document format.");
    }

    public static string Extension(string mediaType) => mediaType switch
    {
        "application/pdf" => ".pdf",
        "image/png" => ".png",
        "image/jpeg" => ".jpg",
        _ => throw new InvalidDataException("Unsupported document format.")
    };
}
