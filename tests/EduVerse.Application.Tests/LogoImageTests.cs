using System.Text;
using EduVerse.Application.Administration;
using Xunit;

namespace EduVerse.Application.Tests;

public sealed class LogoImageTests
{
    private static byte[] Png(int width, int height) =>
    [
        0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, 0x49, 0x48, 0x44, 0x52,
        0, 0, (byte)(width >> 8), (byte)width, 0, 0, (byte)(height >> 8), (byte)height,
        8, 6, 0, 0, 0, 0, 0, 0, 0
    ];

    // Start of image, an application segment to skip over, then the start-of-frame with the size.
    private static byte[] Jpeg(int width, int height) =>
    [
        0xFF, 0xD8, 0xFF, 0xE0, 0, 4, 0, 0,
        0xFF, 0xC0, 0, 11, 8, (byte)(height >> 8), (byte)height, (byte)(width >> 8), (byte)width, 1, 1, 0x11, 0,
        0xFF, 0xD9
    ];

    [Fact]
    public void AcceptsPngAndJpegByContent()
    {
        Assert.Equal("image/png", LogoImage.RequireContentType(Png(200, 200)));
        Assert.Equal("image/jpeg", LogoImage.RequireContentType(Jpeg(2000, 100)));
    }

    [Theory]
    [InlineData("<svg xmlns='http://www.w3.org/2000/svg'><script>alert(1)</script></svg>")]
    [InlineData("<!doctype html><html><body>not an image at all, only text</body></html>")]
    [InlineData("")]
    public void RejectsAnythingElse(string content) =>
        Assert.Throws<ArgumentException>(() => LogoImage.RequireContentType(Encoding.UTF8.GetBytes(content)));

    [Fact]
    public void RejectsHugeDimensionsAndLargeFiles()
    {
        Assert.Throws<ArgumentException>(() => LogoImage.RequireContentType(Png(2001, 10)));
        Assert.Throws<ArgumentException>(() => LogoImage.RequireContentType(Jpeg(10, 30000)));
        var large = new byte[LogoImage.MaxBytes + 1];
        Png(10, 10).CopyTo(large, 0);
        Assert.Throws<ArgumentException>(() => LogoImage.RequireContentType(large));
    }
}
