using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace StandardCsvAnonymize.Core;

internal static class RegexSubstitution
{
    private const int FieldLimit = 1_048_576;
    private const string TooLong = "正規表現の置換結果が長すぎます。";
    private const string Timeout = "正規表現の処理が制限時間を超えました。条件を簡単にしてください。";

    private static Regex Parse(string pattern) =>
        new(pattern, RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(200));

    public static string? Validate(string? pattern, string? replacement)
    {
        if (pattern is not { Length: > 0 and <= 1024 } || pattern.Contains('\0'))
            return "検索パターンは 1～1,024 文字で指定してください。";
        if (replacement is not { Length: <= 1024 } || replacement.Contains('\0'))
            return "置換文字列は 1,024 文字以内で指定してください。";
        try { _ = Parse(pattern); }
        catch (RegexParseException e) { return $"正規表現の {e.Offset} 文字目付近を確認してください。"; }
        catch (ArgumentException) { return "正規表現が不正です。"; }
        return null;
    }

    public static Func<string, string> Create(string pattern, string replacement)
    {
        var regex = Parse(pattern);
        var references = replacement.Count(c => c == '$');
        return input =>
        {
            try
            {
                var start = Stopwatch.GetTimestamp();
                var match = regex.Match(input);
                if (!match.Success) return input;
                var result = new StringBuilder();
                int offset = 0;
                // Bound total work even when each individual match completes within its timeout.
                while (match.Success)
                {
                    if (Stopwatch.GetElapsedTime(start).TotalSeconds > 1) throw new UserError(Timeout);
                    result.Append(input, offset, match.Index - offset);
                    if (result.Length > FieldLimit || (long)input.Length * references > 8 * FieldLimit)
                        throw new UserError(TooLong);
                    var value = references == 0 ? replacement : match.Result(replacement);
                    if (value.Length > FieldLimit - result.Length) throw new UserError(TooLong);
                    result.Append(value);
                    offset = match.Index + match.Length;
                    match = match.NextMatch();
                }
                if (input.Length - offset > FieldLimit - result.Length) throw new UserError(TooLong);
                return result.Append(input, offset, input.Length - offset).ToString();
            }
            catch (RegexMatchTimeoutException) { throw new UserError(Timeout); }
        };
    }
}
