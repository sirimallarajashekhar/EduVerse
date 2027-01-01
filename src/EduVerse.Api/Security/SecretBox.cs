using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace EduVerse.Api.Security;

/// <summary>
/// Encrypts values kept in the database with AES-256-GCM. The key (<c>Encryption:Key</c>, 32 random bytes in
/// base64) lives in secret storage, so a copy of the database alone reveals nothing.
/// Layout: version (1), nonce (12), tag (16), ciphertext.
/// </summary>
public sealed class SecretBox
{
    private const byte Version=1;
    private const int NonceSize=12,TagSize=16,Header=1+NonceSize+TagSize;
    private readonly byte[]? key;

    public SecretBox(IConfiguration config)
    {
        var bytes=new byte[33];
        if(Convert.TryFromBase64String(config["Encryption:Key"]?.Trim()??"",bytes,out var length)&&length==32)
            key=bytes[..32];
    }

    /// <summary>False while the key is missing or is not 32 bytes of base64.</summary>
    public bool Ready=>key is not null;

    /// <param name="purpose">What the value is for. It only decrypts with the same purpose, so rows cannot be swapped.</param>
    public byte[] Seal<T>(T value,string purpose)
    {
        var plain=JsonSerializer.SerializeToUtf8Bytes(value);
        var box=new byte[Header+plain.Length];
        box[0]=Version;
        RandomNumberGenerator.Fill(box.AsSpan(1,NonceSize));
        using var aes=new AesGcm(Key(),TagSize);
        aes.Encrypt(box.AsSpan(1,NonceSize),plain,box.AsSpan(Header),box.AsSpan(1+NonceSize,TagSize),
            Encoding.UTF8.GetBytes(purpose));
        return box;
    }

    /// <exception cref="CryptographicException">Another key was used, or the value was changed.</exception>
    public T Open<T>(byte[] box,string purpose)
    {
        if(box.Length<Header||box[0]!=Version)throw new CryptographicException("Unknown encrypted value.");
        var plain=new byte[box.Length-Header];
        using var aes=new AesGcm(Key(),TagSize);
        aes.Decrypt(box.AsSpan(1,NonceSize),box.AsSpan(Header),box.AsSpan(1+NonceSize,TagSize),plain,
            Encoding.UTF8.GetBytes(purpose));
        return JsonSerializer.Deserialize<T>(plain)??throw new CryptographicException("Empty encrypted value.");
    }

    private byte[] Key()=>key??throw new InvalidOperationException("Encryption:Key is not configured.");
}
