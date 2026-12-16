using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace StandardCsvAnonymize.Core;

public enum HmacFormat
{
    HexLower, HexUpper, Digits, Letters, UpperLetters, UpperAlphanumeric, Base64, Base64Url
}

// Only the public formatting options are serializable. The key stays in SessionKey.
public sealed record HmacOutput(HmacFormat Format, int Length)
{
    public static HmacOutput Default { get; } = new(HmacFormat.HexLower, 64);

    public static int Maximum(HmacFormat format) => format switch
    {
        HmacFormat.HexLower or HmacFormat.HexUpper => 64,
        HmacFormat.Digits or HmacFormat.Letters or HmacFormat.UpperLetters or HmacFormat.UpperAlphanumeric => 64,
        HmacFormat.Base64 => 44,     // Includes the final '='.
        HmacFormat.Base64Url => 43,  // No padding.
        _ => 0
    };

    public string? Validate()
    {
        int max = Maximum(Format);
        if (max == 0) return "HMAC の出力形式を選択してください。";
        return Length < 1 || Length > max ? $"HMAC の出力桁数は 1～{max} の整数で指定してください。" : null;
    }

    // Called only from a validated rule. A shorter length always takes a prefix of
    // the same representation, independent of the CSV, column, culture or machine.
    internal string Encode(ReadOnlySpan<byte> digest)
    {
        if (digest.Length != HMACSHA256.HashSizeInBytes)
            throw new UserError("HMAC の変換結果が不正です。");
        Span<char> buffer = stackalloc char[64];
        try
        {
            switch (Format)
            {
                case HmacFormat.HexLower:
                    if (!Convert.TryToHexStringLower(digest, buffer, out _)) throw new UserError("16進数に変換できません。");
                    break;
                case HmacFormat.HexUpper:
                    if (!Convert.TryToHexString(digest, buffer, out _)) throw new UserError("16進数に変換できません。");
                    break;
                case HmacFormat.Base64:
                case HmacFormat.Base64Url:
                    if (!Convert.TryToBase64Chars(digest, buffer, out int written)) throw new UserError("Base64 に変換できません。");
                    if (Format == HmacFormat.Base64Url)
                    {
                        buffer[..written].Replace('+', '-');
                        buffer[..written].Replace('/', '_');
                    }
                    break;
                case HmacFormat.Digits:
                    Fill(digest, buffer[..Length], "0123456789", "StandardCsvAnonymize/v1/digits"u8);
                    break;
                case HmacFormat.Letters:
                    Fill(digest, buffer[..Length], "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz",
                        "StandardCsvAnonymize/v1/letters"u8);
                    break;
                case HmacFormat.UpperLetters:
                    Fill(digest, buffer[..Length], "ABCDEFGHIJKLMNOPQRSTUVWXYZ", "StandardCsvAnonymize/v1/upper"u8);
                    break;
                case HmacFormat.UpperAlphanumeric:
                    Fill(digest, buffer[..Length], "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ", "StandardCsvAnonymize/v1/upper-alnum"u8);
                    break;
                default:
                    throw new UserError("未対応の HMAC 出力形式です。");
            }
            return new string(buffer[..Length]);
        }
        finally { CryptographicOperations.ZeroMemory(MemoryMarshal.AsBytes(buffer)); }
    }

    // RFC 5869 Expand with the HMAC result as PRK. The versioned labels are part
    // of the file format. Reject the incomplete final bucket to avoid modulo bias.
    private static void Fill(ReadOnlySpan<byte> digest, Span<char> output, string alphabet, ReadOnlySpan<byte> label)
    {
        Span<byte> bytes = stackalloc byte[256];
        int threshold = 256 - 256 % alphabet.Length;
        int count = output.Length <= 24 ? 32 : output.Length <= 48 ? 64 : 96;
        try
        {
            int used = 0, offset = 0;
            while (true)
            {
                HKDF.Expand(HashAlgorithmName.SHA256, digest, bytes[..count], label);
                foreach (byte value in bytes[offset..count])
                {
                    if (value >= threshold) continue;
                    output[used++] = alphabet[value % alphabet.Length];
                    if (used == output.Length) return;
                }
                // Longer HKDF output has the same prefix. Bound work and fail closed.
                if (count == bytes.Length) throw new UserError("HMAC の変換に必要な文字数を生成できませんでした。");
                offset = count;
                count = bytes.Length;
            }
        }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }
}
