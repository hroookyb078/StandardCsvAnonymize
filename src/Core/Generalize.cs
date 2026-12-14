using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace StandardCsvAnonymize.Core;

internal static partial class Generalize
{
    [GeneratedRegex(@"\A(?<date>[0-9]{4}(?:[0-9]{4}|年[0-9]{1,2}月[0-9]{1,2}日|(?<sep>[-./])[0-9]{1,2}\k<sep>[0-9]{1,2}))(?:[ T](?:[01]?[0-9]|2[0-3]):[0-5][0-9](?::[0-5][0-9](?:\.[0-9]{1,7})?)?(?:Z|[+-](?:0[0-9]|1[0-4]):[0-5][0-9])?)?\z")]
    private static partial Regex CalendarDate();

    public static string Date(string value, DateUnit unit)
    {
        if (string.IsNullOrWhiteSpace(value)) return "";
        var match = CalendarDate().Match(value.Trim().Normalize(NormalizationForm.FormKC));
        var date = match.Groups["date"].Value;
        var separator = match.Groups["sep"].Value;
        var pattern = date.Contains('年') ? "yyyy年M月d日" :
            separator.Length == 0 ? "yyyyMMdd" : $"yyyy{separator}M{separator}d";
        if (!match.Success || !DateOnly.TryParseExact(date, pattern, CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var parsed))
            throw new UserError("日付を判別できません。西暦の年月日と日付の形式を確認してください。");
        var result = new DateOnly(parsed.Year, unit == DateUnit.Year ? 1 : parsed.Month,
            unit == DateUnit.Day ? parsed.Day : 1);
        return result.ToString(separator.Length == 0 ? pattern : $"yyyy{separator}MM{separator}dd",
            CultureInfo.InvariantCulture);
    }

    [GeneratedRegex(@"[0-9０-９]+(?:[,，][0-9０-９]+)*(?:[.．][0-9０-９]+)?")]
    private static partial Regex NumericPart();

    public static string Numbers(string value, int significant, Rounding mode)
    {
        // Work on digits rather than floating point values so long IDs and exact ties do not lose precision.
        return NumericPart().Replace(value, match =>
        {
            string original = match.Value;
            string normal = original.Normalize(NormalizationForm.FormKC);
            int point = normal.IndexOf('.');
            string integer = point < 0 ? normal : normal[..point];
            bool grouped = integer.Contains(',');
            if (grouped)
            {
                string[] groups = integer.Split(',');
                if (groups[0].Length > 3 || groups.Skip(1).Any(g => g.Length != 3))
                    throw new UserError("数値の桁区切りを確認してください。");
                integer = integer.Replace(",", "");
            }

            var digits = (integer + (point < 0 ? "" : normal[(point + 1)..])).ToCharArray();
            int first = Array.FindIndex(digits, c => c != '0');
            int cut = first + significant;
            if (first < 0 || cut >= digits.Length || !digits.AsSpan(cut).ContainsAnyExcept('0')) return original;

            bool negative = match.Index > 0 && value[match.Index - 1] is '-' or '－' or '−';
            bool increment = mode switch
            {
                Rounding.Up => !negative,
                Rounding.Down => negative,
                _ => digits[cut] >= '5'
            };
            digits.AsSpan(cut).Fill('0');
            for (int i = cut - 1; increment && i >= 0; i--)
            {
                increment = digits[i] == '9';
                digits[i] = increment ? '0' : (char)(digits[i] + 1);
            }

            bool wide = original[0] >= '０';
            char groupMark = original.Contains('，') ? '，' : ',';
            var output = new StringBuilder(original.Length + 2);
            int width = integer.Length + (increment ? 1 : 0);
            if (increment) output.Append(wide ? '１' : '1');
            for (int i = 0; i < digits.Length; i++)
            {
                int left = integer.Length - i;
                if (left == 0) output.Append(original.Contains('．') ? '．' : '.');
                else if (grouped && left > 0 && left < width && left % 3 == 0)
                    output.Append(groupMark);
                output.Append(wide ? (char)(digits[i] + ('０' - '0')) : digits[i]);
            }
            return output.ToString();
        });
    }
}
