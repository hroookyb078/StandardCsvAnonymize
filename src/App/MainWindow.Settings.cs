using System.IO;
using StandardCsvAnonymize.Core;
using StandardCsvAnonymize.Infrastructure;
using Microsoft.Win32;

namespace StandardCsvAnonymize.App;

public partial class MainWindow
{
    private async void ImportPersonalItems()
    {
        var dialog = new OpenFileDialog
        {
            Title = "個人情報の項目名称をインポート", Filter = "項目名称 (*.json)|*.json", AddToRecent = false
        };
        if (_dialogs.Choose(dialog) is not { } path) return;
        await Execute("個人情報の項目名称を検証中", async (_, _) =>
        {
            var items = await _storage.ReadAsync(path, () => PersonalDictionary.Import(path));
            if (!Confirm($"画面上の一覧を読み込んだ {items.Length} 件で置き換えますか？\n「設定を保存」を押すまで保存内容は変わりません。")) return;
            OptionsPanel.ShowNames(items);
            Status.Text = $"{items.Length} 件を読み込みました。内容を確認して「設定を保存」を押してください。";
        }, loading: true);
    }

    private async void ExportPersonalItems(PersonalTerm[] items)
    {
        var dialog = new SaveFileDialog
        {
            Title = "個人情報の項目名称をエクスポート", Filter = "項目名称 (*.json)|*.json", DefaultExt = ".json",
            FileName = "personal-items.json", AddToRecent = false, OverwritePrompt = false
        };
        if (_dialogs.Choose(dialog) is not { } path) return;
        await Execute("個人情報の項目名称を書き出し中", async (_, _) =>
        {
            var target = await _storage.ReadAsync(path, () => new Destination(path));
            SettingsProfile.ValidateExport(target, true);
            if (string.Equals(target.Path, _profile.TermsPath, StringComparison.OrdinalIgnoreCase))
                throw new UserError("現在使用中のファイルです。別の場所または名前を指定してください。");
            if (target.Exists && !Confirm("既存の JSON ファイルを上書きしますか？")) return;
            await _storage.WriteAsync(path, () => PersonalDictionary.Export(items, target, target.Exists));
            Status.Text = $"{items.Length} 件の項目名称を書き出しました。";
        });
    }

    internal async void DistributeSettings(Preferences settings, string folder)
    {
        await Execute("配布用の設定を書き出し中", async (_, _) =>
        {
            var profile = new SettingsProfile(folder);
            if (Path.TrimEndingDirectorySeparator(profile.Folder).Equals(
                    Path.TrimEndingDirectorySeparator(_profile.Folder), StringComparison.OrdinalIgnoreCase))
                throw new UserError("現在の設定と別のフォルダーを選択してください。");
            if (await _storage.ReadAsync(folder, profile.HasFiles) &&
                !Confirm("配布先の setting.json と personal-items.json を上書きしますか？")) return;
            await _storage.WriteAsync(folder, () => profile.Save(settings with { LayoutFolder = profile.Defaults.LayoutFolder }));
            Status.Text = "設定を2ファイルに書き出しました。配布先では EXE と同じフォルダーに置いてください。";
        });
    }
}
