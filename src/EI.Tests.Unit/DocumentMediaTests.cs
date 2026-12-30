using EI.Blobs;
using Xunit;

namespace EI.Tests.Unit;

public sealed class DocumentMediaTests
{
    [Theory]
    [InlineData("255044462D312E37", "application/pdf", ".pdf")]
    [InlineData("89504E470D0A1A0A00", "image/png", ".png")]
    [InlineData("FFD8FFE0", "image/jpeg", ".jpg")]
    public void The_file_itself_decides_its_type(string hex, string media, string extension)
    {
        Assert.Equal(media, DocumentMedia.Detect(Convert.FromHexString(hex)));
        Assert.Equal(extension, DocumentMedia.Extension(media));
    }

    [Theory]
    [InlineData("")]
    [InlineData("25504446")]
    [InlineData("3C68746D6C3E")]
    [InlineData("89504E47")]
    [InlineData("4D5A9000")]
    public void Other_files_are_refused(string hex) =>
        Assert.Throws<InvalidDataException>(() => DocumentMedia.Detect(Convert.FromHexString(hex)));

    [Fact]
    public void A_file_over_the_limit_is_refused()
    {
        var bytes = new byte[LocalBlobStore.MaximumBytes + 1];
        "%PDF-"u8.CopyTo(bytes);
        Assert.Throws<InvalidDataException>(() => DocumentMedia.Detect(bytes));
        Assert.Equal("application/pdf", DocumentMedia.Detect(bytes.AsSpan(0, LocalBlobStore.MaximumBytes)));
        Assert.Throws<InvalidDataException>(() => DocumentMedia.Extension("text/html"));
    }
}
