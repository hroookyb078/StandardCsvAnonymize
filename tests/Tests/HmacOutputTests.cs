using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using StandardCsvAnonymize.Core;
using StandardCsvAnonymize.Infrastructure;

namespace StandardCsvAnonymize.Tests;

public sealed class HmacOutputTests : FileTests
{
    private static Rule Format(HmacFormat format, int length) =>
        new(Method.HmacSha256, new(Hmac: new(format, length)));

    private static Assignment Field(string name, HmacFormat format, int length) =>
        new(name, Format(format, length), Origin.Manual);

    private static RuleChoice? NoConflict(GroupConflict _) => throw new InvalidOperationException("Unexpected conflict");

    private static SessionKey ExampleKey()
    {
        var key = new SessionKey();
        // RFC 4231 test case 1. Pad the public example to the 32-byte session key size.
        key.Restore(string.Concat(Enumerable.Repeat("0b", 20)) + new string('0', 24));
        return key;
    }

    [Theory]
    [InlineData(HmacFormat.HexLower, 64, "0123456789abcdef")]
    [InlineData(HmacFormat.HexUpper, 64, "0123456789ABCDEF")]
    [InlineData(HmacFormat.Digits, 64, "0123456789")]
    [InlineData(HmacFormat.Letters, 64, "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz")]
    [InlineData(HmacFormat.UpperLetters, 64, "ABCDEFGHIJKLMNOPQRSTUVWXYZ")]
    [InlineData(HmacFormat.UpperAlphanumeric, 64, "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789")]
    [InlineData(HmacFormat.Base64, 44, "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz+/=")]
    [InlineData(HmacFormat.Base64Url, 43, "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz-_")]
    public void EverySupportedLengthIsAStablePrefix(HmacFormat format, int maximum, string alphabet)
    {
        using var key = ExampleKey();
        Assert.Equal(maximum, HmacOutput.Maximum(format));
        const string input = "００1-カナ 𠮷";
        string full = Format(format, maximum).Compile(key)(input);
        Assert.Equal(maximum, full.Length);
        Assert.All(full, c => Assert.Contains(c, alphabet));
        for (int length = 1; length <= maximum; length++)
        {
            var convert = Format(format, length).Compile(key);
            Assert.Equal("", convert(""));
            Assert.Equal(full[..length], convert(input));
            Assert.Equal(length, convert(" ").Length);
        }
        foreach (int bad in new[] { int.MinValue, -1, 0, maximum + 1, int.MaxValue })
            Assert.Throws<UserError>(() => Format(format, bad).Compile(key));
    }

    [Fact]
    public void HexAndBase64AreDirectEncodingsOfTheRawMac()
    {
        using var key = ExampleKey();
        foreach (var value in new[] { "001", "1", "a", "Ａ", "Hi There", "  ", "＋\n/=", "ｻﾝﾌﾟﾙ🌱" })
        {
            var raw = HMACSHA256.HashData(Convert.FromHexString(key.Reveal()), Encoding.UTF8.GetBytes(value));
            Assert.Equal(Convert.ToHexStringLower(raw), key.Hash(value));
            Assert.Equal(key.Hash(value), Format(HmacFormat.HexLower, 64).Compile(key)(value));
            Assert.Equal(Convert.ToHexString(raw), Format(HmacFormat.HexUpper, 64).Compile(key)(value));
            var b64 = Convert.ToBase64String(raw);
            Assert.Equal(b64, Format(HmacFormat.Base64, 44).Compile(key)(value));
            Assert.Equal(b64.Replace('+', '-').Replace('/', '_').TrimEnd('='),
                Format(HmacFormat.Base64Url, 43).Compile(key)(value));
        }
    }

    [Theory]
    [InlineData(HmacFormat.Digits, "35618502835979780373811723738309", "60838111095362800089532644560200")]
    [InlineData(HmacFormat.Letters, "essacNYhlhDyuJGmhRHlTzRRQMqZJlQh", "EPqZJchTHsGNRuvkjJavQQJRSRKlEnhS")]
    [InlineData(HmacFormat.UpperLetters, "DBWDXNQPSGMTHVSPTLTSLPINVIPUEDOU", "HHWFUMNXRJUUDVJFBYNAQXXNWTVTILCB")]
    [InlineData(HmacFormat.UpperAlphanumeric, "1ASSCM25ARDTHIK1JOZ4LN093MU2Q0T1", "DWGEEQ0UFYZVEKY3OYT2RKCIDLYN1QDE")]
    public void RestrictedAlphabetsMatchIndependentExpandAndRejectionVectors(HmacFormat format, string first, string next)
    {
        using var key = ExampleKey();
        Assert.Equal(first + next, Format(format, 64).Compile(key)("Hi There"));
    }

    [Fact]
    public void LettersUseAll52SymbolsAndPreserveCaseWhenDetectingCollisions()
    {
        using var key = ExampleKey();
        var field = Field("ID", HmacFormat.Letters, 1);
        var convert = field.Rule.Compile(key);
        var examples = Enumerable.Range(0, 1024).Select(i => $"test-{i}").GroupBy(convert)
            .Select(group => group.First()).ToArray();
        Assert.Equal("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz",
            string.Concat(examples.Select(convert).Order(StringComparer.Ordinal)));
        var path = FileAt("letters.csv");
        File.WriteAllLines(path, ["ID", .. examples]);
        Assert.Empty(CsvService.HmacSampleCollisions(CsvService.Inspect(path, sampleSize: 52), [field], key));
    }

    [Fact]
    public void CompiledConvertersUseTheLiveKeyAndDoNotKeepItAfterClose()
    {
        using var key = ExampleKey();
        var original = key.Reveal();
        foreach (var format in Enum.GetValues<HmacFormat>())
        {
            var convert = Format(format, 24).Compile(key);
            string value = convert("0001");
            Assert.NotEqual(value, convert("1"));
            key.Restore(new string('1', 64));
            Assert.NotEqual(value, convert("0001"));
            key.Restore(original);
            Assert.Equal(value, convert("0001"));
        }
        var saved = Format(HmacFormat.Digits, 8).Compile(key);
        key.Dispose();
        Assert.Throws<ObjectDisposedException>(() => saved("1"));
    }

    [Fact]
    public void InvalidFormatsAndParametersCannotBeCompiledOrSaved()
    {
        using var key = ExampleKey();
        Assert.Throws<UserError>(() => Format((HmacFormat)999, 16).Compile(key));
        Assert.Throws<UserError>(() => Format(HmacFormat.HexUpper, 8).Compile());
        Assert.Throws<UserError>(() => new Rule(Method.Keep, new(Hmac: HmacOutput.Default)).Compile(key));
        Assert.Throws<UserError>(() => new Rule(Method.HmacSha256, new(Digits: 4, Hmac: HmacOutput.Default)).Compile(key));
        Assert.Throws<UserError>(() => Mapping.Create("テスト", ["ID"], [Field("ID", HmacFormat.Base64, 45)]));
        Assert.Throws<UserError>(() => MaskingGroup.Create("テスト").Merge([Field("ID", HmacFormat.Digits, 0)], NoConflict));
    }

    [Fact]
    public void JsonAndDictionaryKeepOnlyPublicOptionsAndMatchAcrossFiles()
    {
        using var key = ExampleKey();
        var formats = Enum.GetValues<HmacFormat>();
        string[] headers = formats.Select(f => f.ToString()).ToArray();
        Assignment[] plan = formats.Select(f => Field(f.ToString(), f, 18)).ToArray();
        var template = Mapping.Create("出力形式", headers, plan);
        var layouts = new LayoutStore(Folder);
        layouts.Save(template);
        var saved = Assert.Single(layouts.Read().Layouts);
        var share = FileAt("shared-layout.json");
        layouts.Export(saved, new(share), false);
        var restored = Mapping.Apply(LayoutStore.Import(share), headers);
        Assert.Equal(plan.Select(a => a.Rule), restored.Select(a => a.Rule));

        var group = MaskingGroup.Create("照合").Merge(restored, NoConflict)!;
        var store = new GroupStore(Folder);
        store.Save(group);
        var dictionary = FileAt("shared-dictionary.json");
        store.Export(store.Read(group.Name), new(dictionary), false);
        var reversed = headers.Reverse().ToArray();
        var linked = GroupStore.Import(dictionary).Apply(Mapping.Empty(reversed), NoConflict)!;
        Assert.Equal(restored.Reverse().Select(a => a.Rule), linked.Select(a => a.Rule));

        const string input = "001-テスト";
        foreach (var path in Directory.GetFiles(Folder, "*.json"))
        {
            string text = File.ReadAllText(path);
            Assert.DoesNotContain(key.Reveal(), text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(input, text);
            Assert.DoesNotContain("secret", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(key.Hash(input), text);
            using var json = JsonDocument.Parse(text);
            var root = json.RootElement;
            var items = root.TryGetProperty("entries", out var entries) ? entries : root.GetProperty("columns");
            foreach (var item in items.EnumerateArray())
            {
                var options = Assert.Single(item.GetProperty("parameters").EnumerateObject());
                Assert.Equal("hmac", options.Name);
                Assert.Equal(["format", "length"], options.Value.EnumerateObject().Select(p => p.Name));
                Assert.Equal(item.GetProperty("header").GetString(), options.Value.GetProperty("format").GetString());
                Assert.Equal(18, options.Value.GetProperty("length").GetInt32());
            }
        }

        string[] Export(string prefix, Assignment[] rules, CsvEncoding encoding)
        {
            var path = FileAt(prefix + ".csv");
            File.WriteAllText(path, string.Join(',', rules.Select(a => a.Header)) + "\r\n" +
                string.Join(',', Enumerable.Repeat(input, rules.Length)) + "\r\n" + new string(',', rules.Length - 1));
            var output = FileAt(prefix + "-out.csv");
            CsvService.Export(CsvService.Inspect(path), rules, new(output), options: new(encoding), key: key);
            var rows = CsvService.Inspect(output, encoding).Sample;
            Assert.All(rows[1], s => Assert.Empty(s));
            Assert.All(rows[0], s => Assert.Equal(18, s.Length));
            return rows[0];
        }
        var first = Export("first", restored, CsvEncoding.Utf8);
        var second = Export("second", linked, CsvEncoding.Cp932);
        Assert.Equal(first, second.Reverse());
    }

    [Fact]
    public void RejectsUnknownMissingAndSensitiveJsonParameters()
    {
        var store = new GroupStore(Folder);
        var group = MaskingGroup.Create("共有").Merge([Field("ID", HmacFormat.Digits, 12)], NoConflict)!;
        store.Save(group);
        string file = FileAt(group.Name + GroupStore.Extension);
        string valid = File.ReadAllText(file);
        foreach (var bad in new[]
        {
            valid.Replace("\"Digits\"", "\"Unknown\""),
            valid.Replace("\"Digits\"", "2"),
            valid.Replace("\"length\": 12", "\"length\": 0"),
            valid.Replace("\"length\": 12", "\"length\": 65"),
            valid.Replace("\"length\": 12", "\"length\": \"12\""),
            valid.Replace("\"length\": 12", "\"length\": 12, \"secret\": \"test\""),
            valid.Replace("\"length\": 12", "\"length\": 12, \"length\": 6"),
            valid.Replace("\"format\": \"Digits\",", ""),
            valid.Replace("\"length\": 12", "\"unexpected\": 12")
        })
        {
            Assert.NotEqual(valid, bad);
            File.WriteAllText(file, bad);
            Assert.Throws<UserError>(() => GroupStore.Import(file));
        }
    }

    [Fact]
    public void DifferentFormatsAndLengthsTriggerDictionaryConflicts()
    {
        var old = Field("ID", HmacFormat.Digits, 8);
        var group = MaskingGroup.Create("照合").Merge([old], NoConflict)!;
        foreach (var replacement in new[] { Field("ID", HmacFormat.Digits, 12), Field("ID", HmacFormat.UpperLetters, 8) })
        {
            Assert.Equal(old.Rule, group.Apply([replacement], _ => new(1, true))![0].Rule);
            Assert.Equal(replacement.Rule, group.Apply([replacement], _ => new(0, true))![0].Rule);
            Assert.Equal(replacement.Rule, group.Merge([replacement], _ => new(1, true))!.Entries[0].ToRule());
            Assert.Same(group, group.Merge([replacement], _ => new(0, true)));
        }
    }

    [Fact]
    public void CsvPreservesLeadingZerosAndCountsFormulaLikeBase64Prefixes()
    {
        using var key = ExampleKey();
        var digits = Field("ID", HmacFormat.Digits, 18);
        var b64 = Field("code", HmacFormat.Base64, 44);
        var url = Field("url", HmacFormat.Base64Url, 43);
        var toDigits = digits.Rule.Compile(key);
        var toBase64 = b64.Rule.Compile(key);
        var inputs = Enumerable.Range(0, 5000).Select(i => $"test-{i}");
        var zero = inputs.First(s => toDigits(s).StartsWith('0'));
        var plus = inputs.First(s => toBase64(s).StartsWith('+'));
        var source = FileAt("source.csv");
        var target = FileAt("target.csv");
        File.WriteAllText(source, $"ID,code,url\n{zero},{plus},{plus}");
        var result = CsvService.Export(CsvService.Inspect(source), [digits, b64, url], new(target), key: key);
        var row = Assert.Single(CsvService.Inspect(target).Sample);
        Assert.Equal(toDigits(zero), row[0]);
        Assert.Equal(18, row[0].Length);
        Assert.StartsWith("0", row[0]);
        Assert.StartsWith("+", row[1]);
        Assert.StartsWith("-", row[2]);
        Assert.Equal(2, result.FormulaCells);
    }

    [Fact]
    public void SampleCollisionCheckIgnoresRepeatedValuesAndBlanksAndReturnsOnlyColumnNumbers()
    {
        using var key = ExampleKey();
        var path = FileAt("sample.csv");
        File.WriteAllLines(path, ["A,B,C,D", .. Enumerable.Range(0, 11).Select(i => $"same,{i},,{i}")]);
        var data = CsvService.Inspect(path);
        var plan = data.Headers.Select(h => Field(h, HmacFormat.Digits, 1)).ToArray();
        Assert.Equal([2, 4], CsvService.HmacSampleCollisions(data, plan, key));
        Assert.Empty(CsvService.HmacSampleCollisions(CsvService.Inspect(path, sampleSize: 1), plan, key));
        Assert.Throws<OperationCanceledException>(() =>
            CsvService.HmacSampleCollisions(data, plan, key, new CancellationToken(true)));
        Assert.Equal(11, CsvService.Export(data, plan, new(FileAt("out.csv")), key: key).Rows);
    }
}
