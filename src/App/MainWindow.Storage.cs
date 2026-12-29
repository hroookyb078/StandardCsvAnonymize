using System.IO;
using StandardCsvAnonymize.Core;
using StandardCsvAnonymize.Infrastructure;

namespace StandardCsvAnonymize.App;

public partial class MainWindow
{
    private readonly StorageAccess _storage;
    private readonly SettingsProfile _local;
    private readonly string? _executableFolder;
    private SettingsProfile _profile;
    private bool _temporaryDefaults;

    private async Task InitializeSettings()
    {
        try
        {
            if (_executableFolder is { } exe)
                _profile = await _storage.ReadAsync(exe, () => new SettingsProfile(_local.Folder, exe));
            var profile = _profile;
            var warnings = new List<string>();
            _settings = await _storage.ReadAsync(profile.Folder, () => profile.Read(warnings.Add));
            foreach (string warning in warnings) Warn(warning);
        }
        catch (Exception ex)
        {
            _profile = _local;
            _settings = _local.Defaults with { AutoApply = false };
            _temporaryDefaults = true;
            Warn($"アプリ設定を読み込めません。\n{Explain(ex)}\nユーザーごとの既定値に切り替え、自動適用を停止しました。元の設定は変更していません。");
        }
        OptionsPanel.ShowOptions(_settings, _profile, _temporaryDefaults);
        ConfigurePersonalNames(_settings.PersonalItems);
        await LoadLibrary();
        await PopulateGroups();
    }

    private void ConfigurePersonalNames(PersonalTerm[]? items)
    {
        _work.ConfigureNames(items);
        LibraryPanel.FilterBar.ConfigureNames(_work.Names);
        DictionaryPanel.FilterBar.ConfigureNames(_work.Names);
        if (_work.Loaded && PreviewPanel.FilterBar.Value.Personal) ShowPreview();
    }

    // Keep the working CSV, its column settings and any uncommitted text. Detach the old
    // library before offering the local one, even if an identifier or name happens to match.
    private async Task<string> UseDefaultLibrary(StorageException failure, bool profileFailed = false)
    {
        string folder = _local.Defaults.LayoutFolder;
        if (profileFailed) _profile = _local;
        _temporaryDefaults = true;
        _settings = _settings with { LayoutFolder = folder, AutoApply = false };
        OptionsPanel.ShowFallback(_settings, _profile);
        _work.LibraryFolderChanged();
        _library = new([], 0);
        _groupFiles.Clear();
        ClearGroup();
        Groups.ItemsSource = null;
        DictionaryPanel.Populate([]);
        RenderLibrary();

        string message = failure.Message + "\n" +
            (profileFailed ? "設定とレイアウトの保存先" : "レイアウトと辞書の保存先") +
            "をユーザーごとの既定フォルダーに切り替え、自動適用を停止しました。\n" +
            "自動での保存や再試行は行いません。保存前に「設定」で保存先を確認してください。";
        if (!failure.IsFor(folder))
        {
            try
            {
                await LoadLibrary();
                await PopulateGroups();
                return message;
            }
            catch (Exception ex) when (ex is StorageException or IOException or UnauthorizedAccessException or ArgumentException)
            {
                _library = new([], 0);
                RenderLibrary();
            }
        }
        return message + "\n既定フォルダーも利用できないため、一覧を空にしました。";
    }

    private async Task<string> StorageWarning(StorageException failure)
    {
        if (failure.IsFor(_profile.Folder)) return await UseDefaultLibrary(failure, true);
        if (failure.IsFor(_settings.LayoutFolder)) return await UseDefaultLibrary(failure);
        return failure.Message + "\n接続を復旧するか、利用できる別の場所を選択してください。";
    }
}
