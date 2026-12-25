using System.IO;
using System.Windows;
using System.Windows.Controls;
using StandardCsvAnonymize.Core;
using StandardCsvAnonymize.Infrastructure;
using Microsoft.Win32;

namespace StandardCsvAnonymize.App;

public partial class MainWindow
{
    private void RenderLibrary(Guid? select = null, int[]? savedIndices = null)
    {
        var items = _library.Layouts.Select(l => new LayoutView(l,
            _work.Data != null && l.Matches(_work.Data.Headers))).OrderByDescending(v => v.IsMatch).ToArray();
        Layouts.ItemsSource = items;
        Layouts.SelectedItem = items.FirstOrDefault(item => item.Layout.Id == select);
        Layouts.IsEnabled = items.Length > 0;
        Layouts.ToolTip = items.Length == 0 ? "保存済みの設定はありません。" : "一致：同じ列順で復元　流用：同名の列を候補として読み込み";
        string warning = _library.Unreadable == 0 ? "" :
            $"読み込めないレイアウトが {_library.Unreadable} 件あります。保存先の JSON を確認してください。";
        LibraryPanel.Populate(items, warning, _work.Loaded, select, savedIndices);
        if (warning != "") Status.Text = warning;
        RefreshActions();
    }

    private async Task LoadLibrary(Guid? select = null)
    {
        var store = Store;
        _library = await _storage.ReadAsync(_settings.LayoutFolder, store.Read);
        RenderLibrary(select ?? _work.Active?.Id);
    }

    private async void RefreshLibrary() => await Execute("一覧を読み込み中", async (_, _) =>
    {
        Status.Text = "レイアウト一覧を更新しました。";
        await LoadLibrary();
    }, loading: true);

    private void LayoutSelected(object sender, SelectionChangedEventArgs e)
    {
        if (_started) RefreshActions();
    }

    private void UseLayout(object sender, RoutedEventArgs e)
    {
        if (Layouts.SelectedItem is LayoutView view) Apply(view.Layout);
    }

    private void DetachLayout(object sender, RoutedEventArgs e)
    {
        if (!_work.Loaded || !CanDiscard()) return;
        _work.ResetLayout();
        Layouts.SelectedIndex = -1;
        ResetFields();
        Status.Text = "適用を解除しました。全列が未設定です。保存済みレイアウトは変更していません。";
    }

    private async void Apply(Layout layout)
    {
        if (_work.Data == null || !CanDiscard()) return;
        await Execute("レイアウトを確認中", async (_, _) =>
        {
            var store = Store;
            await _storage.ReadAsync(_settings.LayoutFolder, () => store.CheckCurrent(layout));
            _work.Apply(layout);
            WorkTab.IsChecked = true;
            Layouts.SelectedValue = layout.Id;
            ResetFields();
            Status.Text = _work.Active != null ? "一致する列設定を復元しました。変換後の値を確認してください。" :
                $"承認待ち {_work.Candidates} 列（保持 {_work.Kept} 列）　新規 {_work.Fields.Count(f => f.Setting.Origin == Origin.New)} 列" +
                $"　重複・競合 {_work.Fields.Count(f => f.Setting.Origin == Origin.Conflict)} 列。候補を確認して承認してください。";
        }, loading: true);
    }

    private void NewLayout(object sender, RoutedEventArgs e)
    {
        if (!SaveNew.IsEnabled) return;
        if (_dialogs.AskName("レイアウトを新規保存", "", "レイアウト名\nヘッダー・固定値・設定の理由は平文で保存されます。\n個人情報や秘密鍵は記載しないでください。") is { } name)
            SaveLayout(name, null);
    }

    private void UpdateLayout(object sender, RoutedEventArgs e)
    {
        if (_work.Active is { } previous && Confirm($"「{previous.Name}」を現在の列設定で更新しますか？"))
            SaveLayout(previous.Name, previous);
    }

    private async void SaveLayout(string name, Layout? previous)
    {
        await Execute("設定を保存中", async (_, _) =>
        {
            var layout = Mapping.Create(name, _work.Data!.Headers, _work.Plan(), previous?.Id);
            var store = Store;
            await _storage.WriteAsync(_settings.LayoutFolder, () => store.Save(layout, previous));
            _work.Attach(layout);
            Status.Text = _work.Ready ? "レイアウトを保存しました。" :
                $"レイアウトを途中保存しました。残り {_work.Pending} 列を確定すると出力できます。";
            await LoadLibrary(layout.Id);
        });
    }

    private bool ConfirmBatch(string target, int count, RuleEdit edit)
    {
        if (count < 2) return true;
        string method = edit.ApplyMethod ? edit.Value.Method.Caption() : "項目ごとの処理を維持";
        string reason = !edit.ApplyReason ? "各項目の理由を維持" : edit.Value.Reason == null ? "消去" : "同じ理由に変更";
        string keep = edit.ApplyMethod && edit.Value.Method == Method.Keep ? "\n「保持」は元の値をそのまま出力します。" : "";
        return Confirm($"{target}の選択した {count:N0} 項目を一括保存しますか？\n" +
            $"処理方法　{method}\n設定の理由　{reason}{keep}\n開いている CSV の列設定は変更しません。", "一括編集の確認");
    }

    private async void SaveLayoutColumn(Layout original, int[] indices, RuleEdit edit)
    {
        if (!_library.Layouts.Any(l => ReferenceEquals(l, original)))
        {
            Warn("レイアウトまたは保存先が変わりました。入力内容を控え、取り消してから一覧を再読み込みしてください。");
            return;
        }
        if (!ConfirmBatch($"レイアウト「{original.Name}」", indices.Length, edit)) return;
        await Execute("レイアウトの項目を保存中", async (_, _) =>
        {
            var store = Store;
            var updated = await _storage.WriteAsync(_settings.LayoutFolder, () =>
            {
                var result = original.EditColumns(indices, edit);
                store.Save(result, original);
                return result;
            });
            // Keep the in-progress CSV intact. An older plan must not overwrite the edited layout.
            if (_work.Active?.Id == original.Id) _work.Attach(null);
            _library = _library with
            {
                Layouts = _library.Layouts.Select(l => l.Id == original.Id ? updated : l)
                    .OrderByDescending(l => l.SavedAt).ToArray()
            };
            RenderLibrary(updated.Id, indices);
            string target = indices.Length == 1 ? $"{indices[0] + 1} 列目" : $"{indices.Length:N0} 列";
            Status.Text = $"{target}の設定を保存しました。" +
                (_work.Loaded ? "開いている CSV の設定は変更していません。反映するには「CSV に適用」を押してください。" : "");
        }, loading: true);
    }

    private async void CopyLayout(Layout original, bool rename)
    {
        string? name = _dialogs.AskName(rename ? "レイアウト名を変更" : "レイアウトを複製",
            rename ? original.Name : original.Name + " のコピー");
        if (name == null) return;
        await Execute("設定を保存中", async (_, _) =>
        {
            var layout = original with { Name = name, Id = rename ? original.Id : Guid.NewGuid(), SavedAt = DateTimeOffset.UtcNow };
            var store = Store;
            await _storage.WriteAsync(_settings.LayoutFolder, () => store.Save(layout, rename ? original : null));
            if (rename && _work.Active?.Id == original.Id) _work.Renamed(layout);
            Status.Text = rename ? "名前を変更しました。" : "レイアウトを複製しました。";
            await LoadLibrary(layout.Id);
        });
    }

    private async void DeleteLayout(Layout layout)
    {
        if (!Confirm($"「{layout.Name}」を削除しますか？\nこの操作は取り消せません。", "レイアウトの削除")) return;
        await Execute("削除中", async (_, _) =>
        {
            var store = Store;
            await _storage.WriteAsync(_settings.LayoutFolder, () => store.Delete(layout));
            if (_work.Active?.Id == layout.Id) _work.Attach(null);
            Status.Text = "レイアウトを削除しました。";
            await LoadLibrary();
        });
    }

    private async void ExportLayout(Layout layout)
    {
        var dialog = new SaveFileDialog
        {
            Title = "レイアウトをエクスポート", Filter = "レイアウト (*.json)|*.json",
            FileName = "masking-rules.json", DefaultExt = ".json", OverwritePrompt = false, AddToRecent = false
        };
        if (_dialogs.Choose(dialog) is not { } path) return;
        await Execute("設定を書き出し中", async (_, _) =>
        {
            var destination = await _storage.ReadAsync(path, () => new Destination(path));
            if (destination.Exists && !Confirm("既存の JSON ファイルを上書きしますか？")) return;
            var store = Store;
            await _storage.ReadAsync(_settings.LayoutFolder, () => store.CheckCurrent(layout));
            await _storage.WriteAsync(path, () => store.Export(layout, destination, destination.Exists));
            Status.Text = "設定をエクスポートしました。共有前にヘッダー名・固定値・設定の理由を確認してください。";
        });
    }

    private async void ImportLayout()
    {
        var dialog = new OpenFileDialog { Title = "レイアウトをインポート", Filter = "レイアウト (*.json)|*.json", AddToRecent = false };
        if (_dialogs.Choose(dialog) is not { } path) return;
        await Execute("設定を検証中", async (_, _) =>
        {
            var input = await _storage.ReadAsync(path, () => LayoutStore.Import(path));
            var name = _dialogs.AskName("新しいレイアウトとしてインポート", input.Name,
                $"{input.Columns.Length} 列中「保持」が {input.Columns.Count(c => c.Method == Method.Keep)} 列あります。\n信頼できる設定だけを読み込んでください。\n\nレイアウト名");
            if (name == null) return;
            var layout = input with { Name = name, Id = Guid.NewGuid(), SavedAt = DateTimeOffset.UtcNow };
            var store = Store;
            await _storage.WriteAsync(_settings.LayoutFolder, () => store.Save(layout));
            Status.Text = "設定をインポートしました。処理方法とパラメーターを確認してください。";
            await LoadLibrary(layout.Id);
        }, loading: true);
    }

    private async void SavePreferences(Preferences value)
    {
        bool filterChanges = _work.Loaded && OnlyPersonal.IsChecked == true &&
            !(value.PersonalItems ?? PersonalNames.Defaults).SequenceEqual(_settings.PersonalItems ?? PersonalNames.Defaults);
        if (filterChanges && Editor.HasDraft &&
            !Confirm("候補の絞り込みを更新すると、反映前の列設定が破棄されます。続けますか？")) return;
        await Execute("設定を保存中", async (_, _) =>
        {
            value.Validate();
            if (_temporaryDefaults && !Confirm("既定フォルダーに切り替えた後の設定です。\n" +
                "表示中の保存先にアプリ設定を保存します。既存の設定がある場合は上書きしますか？")) return;
            Library library;
            try
            {
                library = await _storage.ReadAsync(value.LayoutFolder, new LayoutStore(value.LayoutFolder).Read);
                await _storage.WriteAsync(value.LayoutFolder, () => Directory.CreateDirectory(value.LayoutFolder));
            }
            catch (StorageException ex)
            {
                Warn(await UseDefaultLibrary(ex));
                return;
            }
            await _storage.WriteAsync(_profile.Folder, () => _profile.Save(value, createLayoutFolder: false));
            _temporaryDefaults = false;
            OptionsPanel.ShowProfile(_profile, false);
            bool changedFolder = value.LayoutFolder != _settings.LayoutFolder;
            if (changedFolder) _work.LibraryFolderChanged();
            _settings = value;
            ConfigurePersonalNames(value.PersonalItems);
            if (filterChanges) BuildTable((Fields.SelectedItem as FieldView)?.Number);
            _library = library;
            Status.Text = "設定を保存しました。";
            RenderLibrary(_work.Active?.Id);
            if (changedFolder) await PopulateGroups();
        });
    }
}
