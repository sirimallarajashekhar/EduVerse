namespace EduVerse.Application.Administration;

public sealed record InstitutionLogo(string ContentType, byte[] Content);

/// <summary>
/// Accepts a logo by its bytes, never by its file name or declared type. Only PNG and JPEG:
/// SVG can carry script. The pixel limit stops a small file from decoding into a huge image.
/// </summary>
public static class LogoImage
{
    public const int MaxBytes = 512 * 1024;
    public const int MaxPixels = 2000;

    public static string RequireContentType(byte[] bytes)
    {
        if (bytes.Length > MaxBytes) throw new ArgumentException("The logo must be 512 KB or smaller.");
        var (type, width, height) = Png(bytes) ?? Jpeg(bytes)
            ?? throw new ArgumentException("The logo must be a PNG or JPG image.");
        if (width is < 1 or > MaxPixels || height is < 1 or > MaxPixels)
            throw new ArgumentException("The logo can be at most 2000 by 2000 pixels.");
        return type;
    }

    private static (string, long, long)? Png(ReadOnlySpan<byte> b)
    {
        ReadOnlySpan<byte> signature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
        if (b.Length < 33 || !b.StartsWith(signature) || !b.Slice(12, 4).SequenceEqual("IHDR"u8)) return null;
        return ("image/png", BigEndian(b.Slice(16, 4)), BigEndian(b.Slice(20, 4)));
    }

    private static (string, long, long)? Jpeg(ReadOnlySpan<byte> b)
    {
        if (b.Length < 4 || b[0] != 0xFF || b[1] != 0xD8) return null;
        var i = 2;
        while (i + 8 < b.Length && b[i] == 0xFF)
        {
            var marker = b[i + 1];
            if (marker == 0xFF) { i++; continue; }
            // Start-of-frame carries the size; C4, C8 and CC share the range but are other segments.
            if (marker is >= 0xC0 and <= 0xCF and not (0xC4 or 0xC8 or 0xCC))
                return ("image/jpeg", BigEndian(b.Slice(i + 7, 2)), BigEndian(b.Slice(i + 5, 2)));
            var length = (int)BigEndian(b.Slice(i + 2, 2));
            if (length < 2) break;
            i += 2 + length;
        }
        return null;
    }

    private static long BigEndian(ReadOnlySpan<byte> bytes)
    {
        long value = 0;
        foreach (var part in bytes) value = (value << 8) | part;
        return value;
    }
}
