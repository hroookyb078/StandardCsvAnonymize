using System.Security.Cryptography;
using System.Text;

namespace StandardCsvAnonymize.Core;

// Owned by the window, independent of all serializable rules and layouts.
public sealed class SessionKey : IDisposable
{
    private const int Size = 32;
    private readonly byte[] _bytes = RandomNumberGenerator.GetBytes(Size);
    // A canceled preview worker may still be finishing one cell as the
    // dispatcher replaces or clears the key. Never hash with a partial key.
    private readonly Lock _gate = new();
    private bool _disposed;

    public static bool IsValid(string text) => text.Length == 2 * Size && text.All(char.IsAsciiHexDigit);

    public string Reveal()
    {
        using var guard = _gate.EnterScope();
        ObjectDisposedException.ThrowIf(_disposed, this);
        return Convert.ToHexStringLower(_bytes);
    }

    public void Restore(string text)
    {
        using var guard = _gate.EnterScope();
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!IsValid(text)) throw new UserError("秘密鍵は半角の16進数で64桁入力してください。");
        Convert.FromHexString(text, _bytes, out _, out _);
    }

    public string Hash(string value) => Hash(value, HmacOutput.Default);

    internal string Hash(string value, HmacOutput output)
    {
        using var guard = _gate.EnterScope();
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (value.Length == 0) return "";
        Span<byte> digest = stackalloc byte[HMACSHA256.HashSizeInBytes];
        byte[] message = Encoding.UTF8.GetBytes(value);
        try
        {
            HMACSHA256.HashData(_bytes, message, digest);
            return output.Encode(digest);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(digest);
            CryptographicOperations.ZeroMemory(message);
        }
    }

    public void Dispose()
    {
        using var guard = _gate.EnterScope();
        CryptographicOperations.ZeroMemory(_bytes);
        _disposed = true;
    }
}
