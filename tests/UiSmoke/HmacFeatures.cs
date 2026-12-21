using System.IO;
using System.Windows;
using StandardCsvAnonymize.App;
using StandardCsvAnonymize.Core;
using StandardCsvAnonymize.Infrastructure;

internal static partial class Program
{
    private static async Task VerifyHmacOutput(string root, RenderView render)
    {
        var profile = new SettingsProfile(Path.Combine(root, "hmac-test"));
        profile.Save(profile.Defaults);
        var first = Path.Combine(profile.Folder, "受注明細.csv");
        var other = Path.Combine(profile.Folder, "取引一覧.csv");
        File.WriteAllLines(first, ["社員番号,注文ID,取引先コード", .. Enumerable.Range(0, 15)
            .Select(i => $"A{i:D4},PO-{i:D3},C-{i:D3}")]);
        File.WriteAllLines(other, ["社員番号,注文ID", .. Enumerable.Range(0, 15).Select(i => $"A{i:D4},PO-{i:D3}")]);
        var dialogs = new TestDialogs { Path = first, Name = "照合用" };
        var w = new MainWindow(profile.Folder, dialogs)
        {
            ShowInTaskbar = false, ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -12000, Top = -12000, Width = 1200, Height = 820
        };
        var vm = (Workspace)w.DataContext;
        var editor = w.Editor;
        dialogs.DisplayedHeaders = () => w.Fields.Items.Cast<FieldView>().Select(f => f.Setting.Header).ToArray();
        w.Show();
        await render(null, w);
        Click(w.OpenFirst);
        await render(null, w);
        editor.StartEditing(Method.HmacSha256);
        var key = vm.Key.Reveal();
        Check(editor.HmacEncoding.Items.Count == Enum.GetValues<HmacFormat>().Length &&
            editor.HmacLength.Text == "64" && editor.After.Text == vm.Key.Hash("A0000") &&
            !editor.KeyDetails.IsExpanded && !editor.Secret.IsVisible, "Old output and private key display by default");
        editor.KeyDetails.IsExpanded = true;
        await render(null, w);
        Check(editor.Secret.IsVisible && editor.Secret.Text == key && !editor.Secret.IsUndoEnabled,
            "Key remains available on request");
        editor.KeyDetails.IsExpanded = false;
        Check(!editor.Secret.IsVisible, "Secret visibility changes before the panel animation completes");
        await render(null, w);
        Check(!editor.Secret.IsVisible, "Closing the key panel hides the key again");
        editor.HmacEncoding.SelectedValue = HmacFormat.HexUpper;
        Check(editor.After.Text == vm.Key.Hash("A0000").ToUpperInvariant(), "Uppercase hex");
        editor.HmacEncoding.SelectedValue = HmacFormat.Base64;
        Check(editor.HmacLength.Text == "44" && editor.After.Text.EndsWith('='), "Full Base64 includes padding");
        editor.HmacEncoding.SelectedValue = HmacFormat.Base64Url;
        Check(editor.HmacLength.Text == "43" && !editor.After.Text.Contains('='), "URL-safe default length");
        editor.HmacLength.Text = "12";
        editor.HmacEncoding.SelectedValue = HmacFormat.UpperAlphanumeric;
        Check(editor.HmacLength.Text == "12" && editor.After.Text.Length == 12 && editor.After.Text.All(c => char.IsAsciiLetterUpper(c) || char.IsAsciiDigit(c)),
            "Switching formats preserves a custom length");
        editor.HmacLength.Text = "46";
        editor.HmacEncoding.SelectedValue = HmacFormat.Base64;
        Check(!editor.Commit.IsEnabled && !w.SaveNew.IsEnabled && editor.Error.Text.Contains("1～44"),
            "Custom lengths out of range do not silently change");
        Click(editor.MaxHmacLength);
        Check(editor.Commit.IsEnabled && editor.HmacLength.Text == "44", "Restore format maximum");
        editor.HmacEncoding.SelectedValue = HmacFormat.Digits;
        foreach (var invalid in new[] { "", "0", "-3", "1.2", " 4", "abc", "65", "999999" })
        {
            editor.HmacLength.Text = invalid;
            Check(!editor.Commit.IsEnabled && !w.SaveNew.IsEnabled && !w.Run.IsEnabled &&
                editor.After.Text == "—" && editor.Error.Text.Contains("1～64"), "Invalid length must block save and export");
        }
        editor.HmacLength.Text = "12";
        editor.Reason.Text = "取引一覧との照合に使用";
        string id = editor.After.Text;
        await render(null, w);
        Check(id.Length == 12 && id.All(char.IsAsciiDigit), "Digits-only preview");
        Check(editor.HmacPreview.Text == id && editor.HmacPreview.IsVisible && editor.HmacCaution.IsVisible,
            "Live preview and short length warning appear together");
        Check(!editor.Secret.IsVisible, "Changing the HMAC options must not reveal the secret");
        Click(editor.Commit);
        await render("hmac-digits", w);
        Check(vm.Fields[0].After == id && vm.Fields[0].MethodHint.Contains("12 桁"), "Committed preview matches draft");

        w.Fields.SelectedIndex = 1;
        editor.Methods.SelectedValue = Method.HmacSha256;
        editor.HmacEncoding.SelectedValue = HmacFormat.UpperLetters;
        editor.HmacLength.Text = "10";
        Check(editor.After.Text.Length == 10 && editor.After.Text.All(char.IsAsciiLetterUpper), "Uppercase letters only");
        editor.HmacEncoding.SelectedValue = HmacFormat.Letters;
        editor.HmacLength.Text = "1";
        Check(editor.Commit.IsEnabled && editor.After.Text.Length == 1 && char.IsAsciiLetter(editor.After.Text[0]),
            "One letter is valid");
        editor.HmacLength.Text = "10";
        string order = editor.After.Text;
        await render("hmac-letters", w);
        Check(order.Length == 10 && order.All(char.IsAsciiLetter) && editor.HmacPreview.Text == order &&
            editor.HmacHint.Text.Contains("大文字と小文字"), "Letters only and case-sensitive matching");
        Click(editor.Commit);
        w.Fields.SelectedIndex = 2;
        editor.Methods.SelectedValue = Method.HmacSha256;
        editor.HmacEncoding.SelectedValue = HmacFormat.Base64;
        string code = editor.After.Text;
        Click(editor.Commit);
        Check(w.Run.IsEnabled && !editor.Secret.IsVisible, "Complete HMAC plan");
        await render("hmac-base64", w);
        w.Width = 960;
        w.Height = 610;
        await render("hmac-small", w);
        void CheckPreview(string value) =>
            Check(editor.HmacEncoding.IsVisible && editor.Commit.IsVisible && editor.HmacPreview.Text == value &&
                editor.HmacPreview.TranslatePoint(new Point(0, editor.HmacPreview.ActualHeight), editor).Y <=
                    (editor.HasDraft ? editor.Draft : (FrameworkElement)editor.Commit).TranslatePoint(new Point(0, 0), editor).Y,
                "Small editor shows the complete preview");
        CheckPreview(code);
        editor.HmacEncoding.SelectedValue = HmacFormat.HexLower;
        await render("hmac-small-draft", w);
        CheckPreview(vm.Key.Hash("C-000"));
        Click(editor.RevertButton);
        await render(null, w);
        Check(editor.HmacPreview.Text == code && !editor.HasDraft, "Discard restores the committed options");
        w.Width = 1200;
        w.Height = 820;

        Click(w.SaveNew);
        await render(null, w);
        Click(w.ReloadFile);
        await render(null, w);
        Check(vm.Active != null && vm.Fields[0].After == id && editor.HmacLength.Text == "12" &&
            editor.HmacEncoding.SelectedValue is HmacFormat.Digits && editor.Reason.Text.Contains("照合"),
            "Reload restores selected format, length and reason");
        w.CompareTab.IsChecked = true;
        await render(null, w);
        var masked = w.PreviewPanel.Bottom;
        Check(masked.Displayed(1, 0) == id && masked.Displayed(1, 1) == order && masked.Displayed(1, 2) == code,
            "Comparison uses identical formatting");
        dialogs.Path = Path.Combine(profile.Folder, "output.csv");
        Click(w.Run);
        await render(null, w);
        Check(CsvService.Inspect(dialogs.Path).Sample[0].SequenceEqual([id, order, code]) &&
            dialogs.LastQuestion.Contains("数字のみ") && dialogs.LastQuestion.Contains("大文字と小文字") &&
            !dialogs.LastQuestion.Contains(key),
            "CSV export matches preview without disclosing the key");

        w.FieldsTab.IsChecked = true;
        w.DictionaryTab.IsChecked = true;
        Click(w.DictionaryPanel.NewGroup);
        await render("hmac-dictionary", w);
        Check(w.CurrentGroup?.Entries[1].Parameters.Hmac == new HmacOutput(HmacFormat.Letters, 10),
            "Dictionary saves per-column HMAC formatting");
        w.WorkTab.IsChecked = true;
        dialogs.Path = other;
        OpenFromMenu(w);
        await render(null, w);
        Check(dialogs.GroupPrompts == 1 && vm.Active == null && vm.Fields[0].After == id && vm.Fields[1].After == order &&
            vm.Fields[0].Setting.Origin == Origin.Group, "Other CSV uses dictionary for a consistent join");

        editor.HmacLength.Text = "1";
        Click(editor.Commit);
        dialogs.Accept = false;
        dialogs.Path = Path.Combine(profile.Folder, "cancelled.csv");
        Click(w.Run);
        await render(null, w);
        Check(!File.Exists(dialogs.Path) && dialogs.LastQuestion.Contains("【重複あり】") &&
            dialogs.LastQuestion.Contains("1 列目") && !dialogs.LastQuestion.Contains("A0000") &&
            !dialogs.LastQuestion.Contains(key), "Collision warning contains positions only; cancellation writes nothing");
        dialogs.Accept = true;
        Click(w.ApplyGroup);
        await render(null, w);
        Check(dialogs.Conflicts == 1 && editor.HmacLength.Text == "12" && vm.Fields[0].After == id,
            "A length-only difference prompts and can restore the dictionary format");
        Check(Directory.EnumerateFiles(profile.Folder, "*.json", SearchOption.AllDirectories)
            .All(path => !File.ReadAllText(path).Contains(key, StringComparison.OrdinalIgnoreCase)),
            "No secret in profile, layout or dictionary");
        w.Close();
        Check(editor.Secret.Text == "", "Clear the hidden key on close");
    }
}
