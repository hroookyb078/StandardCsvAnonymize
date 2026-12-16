using System.Globalization;
using System.Text;

namespace StandardCsvAnonymize.Core;

// Only messages created here or by the I/O layer may be shown verbatim in the UI.
public sealed class UserError(string message) : Exception(message);

public enum Method
{
    Unset, Keep, Blank, FixedValue, MaskCharacters, ReplaceDigits, Partial, FixedDate,
    RegexReplace, RoundDate, TrimAddress, RoundNumber, HmacSha256
}
public enum DateUnit { Year, Month, Day }
public enum AddressLevel { Prefecture, Municipality }
public enum Rounding { Up, Down, Nearest }

public sealed record Parameters(
    string? Character = null, string? Value = null, int? Prefix = null, int? Suffix = null,
    bool? ReplaceEmpty = null, string? Pattern = null, string? Replacement = null,
    DateUnit? DateUnit = null, AddressLevel? AddressLevel = null, int? Digits = null, Rounding? Rounding = null,
    HmacOutput? Hmac = null);

public sealed record Rule(Method Method, Parameters Parameters, string? Reason = null)
{
    public static Rule Unset { get; } = new(Method.Unset, new());
    public const int MaxReasonLength = 1024;

    public static bool ValidReason(string? text) => text == null ||
        (text.Length <= MaxReasonLength && !text.Any(c => char.IsControl(c) && c is not ('\r' or '\n' or '\t')));

    public string? Error
    {
        get
        {
            if (!ValidReason(Reason))
                return "設定の理由・考え方は制御文字を含めず、1,024文字以内で入力してください。";
            var p = Parameters;
            if (p is null) return "パラメーターがありません。";
            switch (Method)
            {
                case Method.Unset:
                    return "処理方法を選択してください。";
                case Method.Keep or Method.Blank when p == new Parameters():
                    return null;
                case Method.HmacSha256 when p == new Parameters(Hmac: p.Hmac):
                    return p.Hmac?.Validate();
                case Method.RegexReplace when p == new Parameters(Pattern: p.Pattern, Replacement: p.Replacement):
                    return RegexSubstitution.Validate(p.Pattern, p.Replacement);
                case Method.RoundDate when p == new Parameters(DateUnit: p.DateUnit):
                    return p.DateUnit is { } unit && Enum.IsDefined(unit) ? null : "日付を丸める単位を選択してください。";
                case Method.TrimAddress when p == new Parameters(AddressLevel: p.AddressLevel):
                    return p.AddressLevel is { } level && Enum.IsDefined(level) ? null : "住所を残す範囲を選択してください。";
                case Method.RoundNumber when p == new Parameters(Digits: p.Digits, Rounding: p.Rounding):
                    if (p.Digits is not (>= 1 and <= 1000)) return "上位の桁数を 1～1,000 で指定してください。";
                    return p.Rounding is { } mode && Enum.IsDefined(mode) ? null : "数値の丸め方を選択してください。";
                case Method.FixedValue or Method.FixedDate when p == new Parameters(Value: p.Value, ReplaceEmpty: p.ReplaceEmpty):
                    if (p.Value is not { Length: > 0 and <= 1024 } || p.Value.Contains('\0'))
                        return "固定値を 1～1,024 文字で入力してください。";
                    if (Method == Method.FixedDate && !DateOnly.TryParseExact(p.Value, "yyyy/MM/dd",
                            CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
                        return "日付は yyyy/MM/dd 形式で正しく入力してください。";
                    return null;
                case Method.Partial when p == new Parameters(Character: p.Character, Prefix: p.Prefix, Suffix: p.Suffix):
                    if (p.Prefix is not (>= 0 and <= 10000) || p.Suffix is not (>= 0 and <= 10000))
                        return "先頭・末尾の保持数を 0～10,000 で指定してください。";
                    return CheckCharacter(p.Character);
                case Method.MaskCharacters or Method.ReplaceDigits when p == new Parameters(Character: p.Character):
                    return CheckCharacter(p.Character);
                default:
                    return "処理方法またはパラメーターが不正です。";
            }
        }
    }

    private static string? CheckCharacter(string? text) =>
        text is { Length: > 0 } && Rune.TryGetRuneAt(text, 0, out var rune)
            && rune.Utf16SequenceLength == text.Length && !Rune.IsControl(rune) && !Rune.IsWhiteSpace(rune)
            && Rune.GetUnicodeCategory(rune) is not (UnicodeCategory.Format or UnicodeCategory.NonSpacingMark
                or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark)
            ? null : "置換文字は空白や制御文字を除く 1 文字で指定してください。";

    public Func<string, string> Compile(SessionKey? key = null)
    {
        if (Error is { } error) throw new UserError(error);
        var p = Parameters;
        if (Method == Method.HmacSha256)
        {
            if (key == null) throw new UserError("HMAC の秘密鍵がありません。");
            var output = p.Hmac ?? HmacOutput.Default;
            return value => key.Hash(value, output);
        }
        return Method switch
        {
            Method.Keep => text => text,
            Method.Blank => _ => "",
            Method.FixedValue or Method.FixedDate => text =>
                text.Length == 0 && p.ReplaceEmpty != true ? "" : p.Value!,
            Method.ReplaceDigits => text => ReplaceDigits(text, p.Character!),
            Method.MaskCharacters => text => Mask(text, p.Character!, 0, 0),
            Method.Partial => text => Mask(text, p.Character!, p.Prefix!.Value, p.Suffix!.Value),
            Method.RegexReplace => RegexSubstitution.Create(p.Pattern!, p.Replacement!),
            Method.RoundDate => text => Generalize.Date(text, p.DateUnit!.Value),
            Method.TrimAddress => text => Generalize.Address(text, p.AddressLevel!.Value),
            Method.RoundNumber => text => Generalize.Numbers(text, p.Digits!.Value, p.Rounding!.Value),
            _ => throw new UserError("未対応の処理方法です。")
        };
    }

    private static string ReplaceDigits(string text, string character)
    {
        var result = new StringBuilder(text.Length);
        foreach (var rune in text.EnumerateRunes())
        {
            if (Rune.IsDigit(rune)) result.Append(character);
            else result.Append(rune);
        }
        return result.ToString();
    }

    // Work in extended grapheme clusters. Short values must never pass through in full.
    private static string Mask(string text, string character, int prefix, int suffix)
    {
        if (text.Length == 0) return "";
        var offsets = StringInfo.ParseCombiningCharacters(text);
        var count = offsets.Length;
        if (count <= prefix + suffix) prefix = suffix = 0;
        var result = new StringBuilder(text.Length);
        result.Append(text, 0, offsets[prefix]);
        var length = count - prefix - suffix;
        if (character.Length == 1) result.Append(character[0], length);
        else for (int i = 0; i < length; i++) result.Append(character);
        if (suffix > 0) result.Append(text.AsSpan(offsets[^suffix]));
        return result.ToString();
    }
}
