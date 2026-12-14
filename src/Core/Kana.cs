using System.Text;

namespace StandardCsvAnonymize.Core;

public static class Kana
{
    private static readonly Dictionary<char, string> HalfWidth = BuildMap();

    private static Dictionary<char, string> BuildMap()
    {
        // Build the reverse map from kana only. Never normalize the user's whole value.
        var map = new Dictionary<char, string>();
        for (char c = 'ｦ'; c <= 'ﾝ'; c++)
        {
            foreach (string suffix in new[] { "", "ﾞ", "ﾟ" })
            {
                string half = c + suffix;
                string full = half.Normalize(NormalizationForm.FormKC);
                if (full.Length == 1) map[full[0]] = half;
            }
        }
        map['・'] = "･";
        return map;
    }

    public static bool CanConvert(string value) => value.Any(HalfWidth.ContainsKey);

    public static string ToHalfWidth(string value)
    {
        var output = new StringBuilder();
        for (int i = 0; i < value.Length; i++)
        {
            char c = value[i];
            if (!HalfWidth.TryGetValue(c, out var half))
            {
                output.Append(c);
                continue;
            }
            output.Append(half);
            // Combining marks belonging to hiragana and other text must be left alone.
            if (i + 1 < value.Length && value[i + 1] is '\u3099' or '\u309A')
                output.Append(value[++i] == '\u3099' ? 'ﾞ' : 'ﾟ');
        }
        return output.ToString();
    }
}
