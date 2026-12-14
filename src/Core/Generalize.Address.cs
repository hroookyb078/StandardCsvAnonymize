using System.Collections.Frozen;
using System.Text;
using System.Text.RegularExpressions;

namespace StandardCsvAnonymize.Core;

internal static partial class Generalize
{
    // デジタル庁「市区町村マスター」を本アプリ用に加工。出典・対象は README を参照。
    private static class Places
    {
        internal static readonly FrozenSet<string> Prefectures;
        internal static readonly FrozenSet<string> Municipalities;
        internal static readonly int MaxLength;

        static Places()
        {
            using var reader = new StreamReader(typeof(Generalize).Assembly.GetManifestResourceStream("Municipalities")!);
            HashSet<string> prefectures = new(StringComparer.Ordinal);
            HashSet<string> municipalities = new(StringComparer.Ordinal);
            while (reader.ReadLine() is { } line)
            {
                var parts = line.Split('|');
                var pref = parts[0];
                var county = parts[1];
                var name = parts[2];
                prefectures.Add(pref);
                municipalities.Add(pref + county + name);
                municipalities.Add(pref + name);
                municipalities.Add(county + name);
                municipalities.Add(name);
            }
            Prefectures = prefectures.ToFrozenSet(StringComparer.Ordinal);
            Municipalities = municipalities.ToFrozenSet(StringComparer.Ordinal);
            MaxLength = municipalities.Max(s => s.Length);
        }
    }

    [GeneratedRegex(@"\A(?:〒?[0-9]{3}[-ー−]?[0-9]{4})")]
    private static partial Regex PostalCode();

    public static string Address(string value, AddressLevel level)
    {
        if (string.IsNullOrWhiteSpace(value)) return "";
        // Only consider a contiguous administrative prefix. Never search within the street or building.
        var prefix = new StringBuilder();
        foreach (char c in value)
        {
            if (!char.IsWhiteSpace(c)) prefix.Append(c);
            if (prefix.Length >= Places.MaxLength + 12 && !char.IsHighSurrogate(c)) break;
        }
        string text = PostalCode().Replace(prefix.ToString().Normalize(NormalizationForm.FormKC), "");
        var set = level == AddressLevel.Prefecture ? Places.Prefectures : Places.Municipalities;
        var lookup = set.GetAlternateLookup<ReadOnlySpan<char>>();
        for (int n = Math.Min(text.Length, Places.MaxLength); n > 0; n--)
            if (lookup.Contains(text.AsSpan(0, n))) return text[..n];
        if (Places.Prefectures.Contains(text)) return text;
        throw new UserError(level == AddressLevel.Prefecture
            ? "住所の先頭に都道府県名が見つかりません。"
            : "住所の市区町村名を判別できません。表記や残す範囲を確認してください。");
    }
}
