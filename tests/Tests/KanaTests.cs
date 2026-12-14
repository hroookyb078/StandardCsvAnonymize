using System.Text;
using StandardCsvAnonymize.Core;
using StandardCsvAnonymize.Infrastructure;

namespace StandardCsvAnonymize.Tests;

public class KanaTests : FileTests
{
    [Fact]
    public void ExplicitConversionDoesNotRewriteOtherCharacters()
    {
        const string original = "ｶﾞ パピプペポ・ヴーｶﾅＡ１ひらがな㌔漢字";
        const string expected = "ｶﾞ ﾊﾟﾋﾟﾌﾟﾍﾟﾎﾟ･ｳﾞｰｶﾅＡ１ひらがな㌔漢字";
        Assert.Equal(expected, Kana.ToHalfWidth(original));
        Assert.Equal(expected, Kana.ToHalfWidth(expected));
        Assert.Equal("か\u3099ｶﾞﾊﾟ", Kana.ToHalfWidth("か\u3099カ\u3099ハ\u309A"));
        Assert.Equal(original, new Rule(Method.FixedValue, new(Value: original)).Compile()("変更前"));
    }

    [Theory]
    [InlineData(CsvEncoding.Cp932)]
    [InlineData(CsvEncoding.Utf8)]
    [InlineData(CsvEncoding.Utf8Bom)]
    public void PreserveMixedWidthValue(CsvEncoding encoding)
    {
        const string fixedText = "ｶﾞｯﾂﾎﾟｰｽﾞ･ﾃｽﾄＡＢガパ";
        var input = FileAt("in.csv");
        var output = FileAt("out.csv");
        File.WriteAllText(input, "名前\n元の値");
        var preview = CsvService.Inspect(input);
        Rule rule = new(Method.FixedValue, new(Value: fixedText));
        Assert.Equal(fixedText, rule.Compile()("入力"));
        var layout = Mapping.Create("固定値", preview.Headers, [new("名前", rule, Origin.Manual)]);
        var store = new LayoutStore(Folder);
        store.Save(layout);
        var saved = Assert.Single(store.Read().Layouts);
        var plan = Mapping.Apply(saved, preview.Headers);
        Assert.Equal(fixedText, plan[0].Rule.Parameters.Value);
        CsvService.Export(preview, plan, new(output), options: new(encoding));
        Encoding codec = encoding == CsvEncoding.Cp932 ? CodePagesEncodingProvider.Instance.GetEncoding(932)!
            : new UTF8Encoding(encoding == CsvEncoding.Utf8Bom);
        var expected = codec.GetPreamble().Concat(codec.GetBytes("名前\n" + fixedText));
        Assert.Equal(expected, File.ReadAllBytes(output));
        Assert.Equal(fixedText, CsvService.Inspect(output).Sample[0][0]);
    }
}
