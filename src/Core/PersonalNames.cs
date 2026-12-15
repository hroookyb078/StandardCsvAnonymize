using System.Text;

namespace StandardCsvAnonymize.Core;

public enum PersonalCategory { Direct, Indirect, Sensitive, Caution }
public enum MatchMode { Partial, Exact }

public sealed record PersonalTerm(string Name, PersonalCategory Category, MatchMode Match);

// Only header hints are normalized. Neither CSV values nor layout matching use these keys.
public sealed class PersonalNames
{
    public static PersonalTerm[] Defaults =>
    [
        new("氏名", PersonalCategory.Direct, MatchMode.Partial),
        ..Group(PersonalCategory.Direct, "氏 名 姓 名前", MatchMode.Exact),
        ..Group(PersonalCategory.Direct, "氏名カナ 氏名フリガナ フリガナ ふりがな 旧姓 職員番号 社員番号 個人番号 " +
            "マイナンバー 基礎年金番号 年金番号 メールアドレス アドレス メール 電話 携帯 FAX ＦＡＸ 住所 所在地"),
        ..Group(PersonalCategory.Indirect, "郵便番号 生年月日 年齢 性別 所属 部署 課 役職 職位 職種 補職 勤務地 " +
            "採用年月日 異動年月日 退職年月日 学歴 資格 通勤経路 通勤手段 家族構成 続柄 扶養人数"),
        ..Group(PersonalCategory.Sensitive, "給料月額 基本給 給与額 賞与額 手当額 所得額 課税額 標準報酬月額 " +
            "銀行口座番号 口座番号 銀行 振込口座 人事評価 業績評価 懲戒処分 病歴 障害情報 健康診断結果 休職理由 傷病名")
    ];

    private static IEnumerable<PersonalTerm> Group(PersonalCategory category, string names,
        MatchMode match = MatchMode.Partial) => names.Split(' ').Select(n => new PersonalTerm(n, category, match));

    private readonly (PersonalTerm Term, string Key)[] _terms;

    public PersonalNames(IEnumerable<PersonalTerm> names)
    {
        HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);
        List<(PersonalTerm, string)> terms = [];
        foreach (var term in names)
        {
            if (term == null || string.IsNullOrWhiteSpace(term.Name) || term.Name.Length > 80 ||
                term.Name.Any(char.IsControl) || term.Name.Trim() != term.Name || Key(term.Name).Length == 0)
                throw new UserError("項目名称は前後の空白や区切り記号だけの入力を避け、1～80文字で指定してください。");
            if (!Enum.IsDefined(term.Match) || !Enum.IsDefined(term.Category))
                throw new UserError("項目の分類と一致方法を選択してください。");
            // Keep the supplied full-width and ASCII FAX entries as separate, orderable rows.
            if (!seen.Add(term.Name)) throw new UserError("同じ項目名称が登録されています。");
            if (seen.Count > 500) throw new UserError("項目名称は500件まで登録できます。");
            terms.Add((term, Key(term.Name)));
        }
        // A short hint such as 課 must not hide a more specific name such as 課税額.
        // OrderBy is stable, so a tie respects the user's saved order.
        _terms = terms.OrderByDescending(t => t.Item1.Match == MatchMode.Exact)
            .ThenByDescending(t => t.Item2.Length).ToArray();
    }

    private static string Key(string text) => new(text.Normalize(NormalizationForm.FormKC)
        .Where(c => !char.IsWhiteSpace(c) && c is not ('-' or '_')).ToArray());

    public PersonalTerm? Find(string header)
    {
        string key = Key(header);
        foreach (var (term, match) in _terms)
        {
            if (term.Match == MatchMode.Exact ? key.Equals(match, StringComparison.OrdinalIgnoreCase) :
                key.Contains(match, StringComparison.OrdinalIgnoreCase)) return term;
        }
        return null;
    }

    public bool Matches(string header) => Find(header) != null;
}
