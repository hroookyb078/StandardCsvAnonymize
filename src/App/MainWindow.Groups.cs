using System.IO;
using System.Windows;
using System.Windows.Controls;
using StandardCsvAnonymize.Core;
using StandardCsvAnonymize.Infrastructure;
using Microsoft.Win32;

namespace StandardCsvAnonymize.App;

public partial class MainWindow
{
    private GroupStore GroupFiles => new(_settings.LayoutFolder);
    internal MaskingGroup? CurrentGroup { get; private set; }
    private bool _listingGroups;

    private void UpdateDictionaryCommands()
    {
        DictionaryPanel.NewGroup.IsEnabled = !Editor.HasDraft && !DictionaryPanel.HasDraft;
        DictionaryPanel.NewGroup.ToolTip = DictionaryPanel.HasDraft ? "編集中の辞書項目を保存または取り消してください。" :
            Editor.HasDraft ? "CSV 処理で編集中の設定を反映または取り消してください。" :
            "確定済みの項目から辞書を作成します。確定した列がない場合は空の辞書を作成します。";
    }

    private void UpdateGroupActions()
    {
        UpdateDictionaryCommands();
        // A loaded list always starts with a choice for clearing the selection.
        var unavailable = Groups.Items.Count switch
        {
            0 => "辞書一覧を再読み込みしてください。",
            1 => "「マスキング辞書」の「新規作成」から辞書を作成できます。",
            _ => null
        };
        Groups.IsEnabled = unavailable == null;
        DictionaryHint.Text = unavailable ?? "レイアウトが自動適用されない場合に、一致する列の設定を提案します。";
        string? blocked = CurrentGroup == null ? unavailable ?? "辞書を選択してください。" :
            Editor.HasDraft ? "編集中の設定を反映または取り消してください。" : null;
        bool ready = blocked == null && _work.Loaded;
        ApplyGroup.IsEnabled = ready && CurrentGroup is { Entries.Length: > 0 };
        SaveGroup.IsEnabled = ready && _work.Fields.Any(f => !f.Pending);
        ApplyGroup.ToolTip = blocked ?? (ApplyGroup.IsEnabled
            ? "辞書と一致する列を確認し、現在の CSV に設定を適用します。"
            : "この辞書に登録された項目はありません。");
        SaveGroup.ToolTip = blocked ?? (SaveGroup.IsEnabled
            ? "CSV の確定済みの列で辞書を更新します。保持を除く場合は右の ▼ から選択してください。"
            : "CSV の列設定を確定すると辞書を更新できます。");
        DictionaryPanel.Display(CurrentGroup);
        Groups.ToolTip = CurrentGroup == null
            ? unavailable ?? "辞書を選択します。新規作成は「マスキング辞書」から行えます。"
            : $"{CurrentGroup.Entries.Length:N0} 項目　{CurrentGroup.Name}{GroupStore.Extension}";
    }

    private void ClearGroup()
    {
        CurrentGroup = null;
        _listingGroups = true;
        try { Groups.SelectedIndex = Groups.Items.Count > 0 ? 0 : -1; }
        finally { _listingGroups = false; }
        UpdateGroupActions();
    }

    private async Task PopulateGroups(string? selected = null)
    {
        ClearGroup();
        var store = GroupFiles;
        _listingGroups = true;
        try
        {
            Groups.ItemsSource = null;
            DictionaryPanel.Populate([]);
            _groupFiles.Clear();
            var files = await _storage.ReadAsync(_settings.LayoutFolder, store.Catalog);
            _groupFiles = files.ToDictionary(f => f.Name, StringComparer.Ordinal);
            var names = files.Select(f => f.Name).ToArray();
            DictionaryPanel.Populate(names);
            Groups.ItemsSource = new[] { new Choice<string>("", names.Length == 0 ? "未登録" : "選択なし") }
                .Concat(names.Select(n => new Choice<string>(n, n))).ToArray();
            Groups.SelectedIndex = 0;
            if (selected != null && names.Contains(selected, StringComparer.Ordinal))
            {
                CurrentGroup = await _storage.ReadAsync(_settings.LayoutFolder, () => store.Read(selected));
                Groups.SelectedValue = selected;
            }
        }
        finally { _listingGroups = false; }
        UpdateGroupActions();
    }

    private async void RefreshGroups(object sender, RoutedEventArgs e)
    {
        if (!DictionaryPanel.MayLeave()) return;
        await Execute("辞書を再読み込み中", async (_, _) =>
        {
            await PopulateGroups(CurrentGroup?.Name);
            Status.Text = "辞書一覧を更新しました。現在の列設定は変更していません。";
        }, loading: true);
    }

    private async void SelectGroup(object sender, SelectionChangedEventArgs e)
    {
        if (_listingGroups || !_started || _operation != null) return;
        if (!DictionaryPanel.MayLeave())
        {
            _listingGroups = true;
            try { Groups.SelectedValue = CurrentGroup?.Name ?? ""; }
            finally { _listingGroups = false; }
            DictionaryPanel.SyncSelection();
            return;
        }
        if (Groups.SelectedValue is not string { Length: > 0 } name)
        {
            ClearGroup();
            Status.Text = "辞書選択を解除しました。現在の列設定は変更していません。";
            return;
        }
        await Execute("辞書を読み込み中", async (_, _) =>
        {
            var store = GroupFiles;
            try { CurrentGroup = await _storage.ReadAsync(_settings.LayoutFolder, () => store.Read(name)); }
            catch { ClearGroup(); throw; }
            Status.Text = _work.Loaded ? "辞書を選択しました。「辞書適用」で現在の CSV にも使えます。" :
                "辞書を選択しました。CSV を開くと一致するヘッダーを確認します。";
        }, loading: true);
    }

    private async void CreateGroup(object sender, RoutedEventArgs e)
    {
        if (Editor.HasDraft) return;
        int confirmed = _work.Fields.Count(f => !f.Pending);
        string note = confirmed == 0 ? "空の辞書を作成します。" :
            $"現在の CSV の確定済み {confirmed} 列を登録します。保持の指定も含みます。";
        var name = _dialogs.AskName("マスキング辞書に名前を付けて保存", "",
            note + "\nレイアウト保存先に「辞書名.group.json」を保存します。\nヘッダー・固定値・設定の理由に個人情報や秘密鍵を含めないでください。\n\n辞書名", true);
        if (name == null) return;
        await Execute("辞書を作成中", async (_, _) =>
        {
            var created = MaskingGroup.Create(name).Merge(_work.Plan(), _dialogs.Resolve);
            if (created == null) { Status.Text = "辞書の作成を取り消しました。"; return; }
            var store = GroupFiles;
            await _storage.WriteAsync(_settings.LayoutFolder, () => store.Save(created));
            await PopulateGroups(created.Name);
            _work.GroupSaved(created);
            Status.Text = $"辞書に {created.Entries.Length:N0} 項目を保存しました。レイアウトは変更していません。";
        });
    }

    private async void CopyGroup(object sender, RoutedEventArgs e)
    {
        if (CurrentGroup is not { } group) return;
        bool rename = sender == DictionaryPanel.RenameButton;
        var name = _dialogs.AskName(rename ? "辞書名を変更" : "辞書を複製",
            rename ? group.Name : group.Name + " のコピー", "新しい辞書名", true);
        if (name == null || rename && name == group.Name) return;
        await Execute("辞書を保存中", async (_, _) =>
        {
            var store = GroupFiles;
            var saved = await _storage.WriteAsync(_settings.LayoutFolder, () => store.Copy(group, name, rename));
            if (rename) _work.DictionaryRenamed(group.Name, name);
            await PopulateGroups(saved.Name);
            Status.Text = rename ? "辞書名を変更しました。" : "選択した辞書を複製しました。";
        });
    }

    private void SaveDictionaryEntry(GroupEntry entry)
    {
        var original = DictionaryPanel.EntryEditor.Original;
        SaveDictionaryRules([entry], group => group.SaveEntry(entry, original), original == null);
    }

    private void SaveDictionaryBatch(GroupEntry[] originals, RuleEdit edit, HeaderMatch? match)
    {
        if (CurrentGroup is { } current && ReferenceEquals(current, DictionaryPanel.EntryEditor.Group) &&
            !ConfirmBatch($"辞書「{current.Name}」", originals.Length, edit, match)) return;
        var targets = match == null ? originals : originals.Select(e => e with { Match = match.Value }).ToArray();
        SaveDictionaryRules(targets, group => group.EditEntries(originals, edit, match), false);
    }

    private async void SaveDictionaryRules(GroupEntry[] targets, Func<MaskingGroup, MaskingGroup> apply, bool adding)
    {
        var panel = DictionaryPanel.EntryEditor;
        // A fallback must never redirect an open editor to a different file.
        if (CurrentGroup is not { } group || !ReferenceEquals(panel.Group, group))
        {
            panel.Failure("辞書または保存先が変わりました。入力内容を控え、取り消してから辞書を選び直してください。");
            return;
        }
        await Execute("辞書の項目を保存中", async (_, _) =>
        {
            var store = GroupFiles;
            var (updated, snapshot) = await _storage.WriteAsync(_settings.LayoutFolder, () =>
            {
                var result = apply(group);
                store.Save(result, group);
                return (result, store.Snapshot(result.Name));
            });
            _groupFiles[updated.Name] = snapshot;
            CurrentGroup = updated;
            _work.DictionaryChanged(updated);
            DictionaryPanel.SelectSaved(updated, targets);
            Status.Text = $"辞書の {targets.Length:N0} 項目を{(adding ? "追加" : "変更")}しました。現在の列設定は変更していません。";
        }, loading: true);
        if (panel.HasDraft)
            panel.Failure("項目は未保存です。入力内容を確認してください。");
    }

    private async void RemoveGroupEntry(object sender, RoutedEventArgs e)
    {
        var entries = DictionaryPanel.SelectedEntries;
        if (CurrentGroup is not { } group || entries.Length == 0 || DictionaryPanel.HasDraft ||
            !ReferenceEquals(group, DictionaryPanel.EntryEditor.Group)) return;
        string targets = DeletionSummary(entries.Select(e => e.ConditionLabel()).ToArray());
        if (!Confirm($"辞書「{group.Name}」から選択した {entries.Length:N0} 項目を削除しますか？\n{targets}\n\n" +
                "この操作は取り消せません。現在の CSV の列設定は変更しません。", "辞書の項目を削除")) return;
        await Execute("辞書を更新中", async (_, _) =>
        {
            var store = GroupFiles;
            var (updated, snapshot) = await _storage.WriteAsync(_settings.LayoutFolder, () =>
            {
                var result = group.RemoveEntries(entries);
                store.Save(result, group);
                return (result, store.Snapshot(result.Name));
            });
            _groupFiles[updated.Name] = snapshot;
            _work.DictionaryChanged(updated);
            CurrentGroup = updated;
            Status.Text = $"辞書から {entries.Length:N0} 項目を削除しました。現在の列設定は変更していません。";
        });
    }

    private async void ImportGroup(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Title = "マスキング辞書をインポート", Filter = "辞書 (*.json)|*.json", AddToRecent = false };
        if (_dialogs.Choose(dialog) is not { } path) return;
        await Execute("辞書の内容を検証中", async (_, _) =>
        {
            var input = await _storage.ReadAsync(path, () => GroupStore.Import(path));
            var name = _dialogs.AskName("新しい辞書としてインポート", input.Name,
                $"{input.Entries.Length:N0} 項目中「保持」が {input.Entries.Count(e => e.Method == Method.Keep):N0} 項目あります。\n" +
                "信頼できる辞書だけを読み込んでください。\n\n辞書名", true);
            if (name == null) return;
            var store = GroupFiles;
            var created = input with { Name = name, SavedAt = DateTimeOffset.UtcNow };
            await _storage.WriteAsync(_settings.LayoutFolder, () => store.Save(created));
            await PopulateGroups(created.Name);
            Status.Text = "辞書をインポートしました。適用前に内容を確認してください。";
        }, loading: true);
    }

    private async void ExportGroup(object sender, RoutedEventArgs e)
    {
        if (CurrentGroup is not { } group) return;
        var dialog = new SaveFileDialog
        {
            Title = "マスキング辞書をエクスポート", Filter = "辞書 (*.json)|*.json", FileName = "masking-dictionary.json",
            DefaultExt = ".json", OverwritePrompt = false, AddToRecent = false
        };
        if (_dialogs.Choose(dialog) is not { } path) return;
        await Execute("辞書を書き出し中", async (_, _) =>
        {
            var target = await _storage.ReadAsync(path, () => new Destination(path));
            SettingsProfile.ValidateExport(target);
            if (!Confirm($"辞書「{group.Name}」を書き出しますか？\n辞書名、ヘッダー、固定値、置換パターン、設定の理由を平文で保存します。" +
                (target.Exists ? "\n既存の JSON ファイルを上書きします。" : ""), "辞書をエクスポート")) return;
            var store = GroupFiles;
            await _storage.CheckAsync(_settings.LayoutFolder);
            await _storage.WriteAsync(path, () => store.Export(group, target, target.Exists));
            Status.Text = "辞書を書き出しました。共有前に内容とアクセス権を確認してください。";
        });
    }

    private void OpenGroupUpdateOptions(object sender, RoutedEventArgs e)
    {
        var menu = SaveGroupOptions.ContextMenu!;
        menu.PlacementTarget = SaveGroupOptions;
        menu.IsOpen = true;
    }

    private async void SaveGroupClick(object sender, RoutedEventArgs e)
    {
        if (CurrentGroup is not { } group || Editor.HasDraft || !_work.Loaded) return;
        bool maskedOnly = sender == SaveMaskedOnly;
        if (maskedOnly && !_work.Fields.Any(f => f.MaskConfirmed))
        {
            Status.Text = "確定済みのマスキング列がありません。辞書は変更していません。";
            return;
        }
        string scope = maskedOnly ? "確定済みのマスキング列のみを保存します。保持は除外します。" :
            "保持を含む確定済みの設定を保存します。";
        await Execute("辞書を更新中", async (_, _) =>
        {
            var store = GroupFiles;
            await _storage.ReadAsync(_settings.LayoutFolder, () => store.CheckCurrent(group));
            var updated = group.Merge(_work.Plan(), _dialogs.Resolve, maskedOnly);
            if (updated == null) { Status.Text = "更新を取り消しました。辞書は変更していません。"; return; }
            if (updated == group)
            {
                _work.GroupSaved(group);
                Status.Text = maskedOnly ? "追加・変更するマスキング項目はありません。保持は除外しました。" :
                    "追加・変更する項目はありません。";
                return;
            }
            int added = updated.Entries.Length - group.Entries.Length;
            int changed = group.Entries.Zip(updated.Entries).Count(pair => pair.First != pair.Second);
            if (!Confirm($"「{group.Name}」の完全一致の設定を {added} 項目追加、{changed} 項目更新します。\n" +
                "前方・後方・部分一致の設定は変更しません。\n" +
                scope + "\nヘッダー・固定値・設定の理由に個人情報や秘密鍵がないことを確認しましたか？",
                "辞書更新")) return;
            _groupFiles[updated.Name] = await _storage.WriteAsync(_settings.LayoutFolder, () =>
            {
                store.Save(updated, group);
                return store.Snapshot(updated.Name);
            });
            CurrentGroup = updated;
            _work.GroupSaved(updated);
            Status.Text = (maskedOnly ? "マスキングのみ辞書に保存しました。" : "辞書を保存しました。") +
                $"追加 {added} 項目、更新 {changed} 項目。レイアウトは変更していません。";
        });
    }

    private async void ApplyGroupClick(object sender, RoutedEventArgs e)
    {
        if (!_work.Loaded || Editor.HasDraft || CurrentGroup == null) return;
        await Execute("辞書を確認中", async (_, _) =>
        {
            var result = await TryGroup();
            if (result == null) { Status.Text = "辞書は適用していません。"; return; }
            BuildTable((Fields.SelectedItem as FieldView)?.Number);
            ShowPreview();
            Status.Text = result;
        });
    }

    private async Task<string?> TryGroup()
    {
        if (CurrentGroup is not { } group || _work.Data == null) return null;
        var store = GroupFiles;
        try { await _storage.ReadAsync(_settings.LayoutFolder, () => store.CheckCurrent(group)); }
        catch (Exception ex) when (ex is UserError or UnauthorizedAccessException or IOException)
        {
            ClearGroup();
            return "選択中の辞書が変更されたか、読み込めませんでした。再読み込みして選択し直してください。";
        }
        var headers = _work.Data.Headers;
        if (group.Entries.Length == 0) return "選択中の辞書は空です。「マスキング辞書」の「項目を追加」か「辞書更新」で登録してください。";
        var review = await Task.Run(() => group.Review(headers));
        if (review.Hits.Count == 0) return "辞書に一致するヘッダーがありません。現在の列設定は変更していません。";
        if (!_dialogs.ApplyGroup(review)) return null;
        var previous = _work.Plan();
        var result = review.Apply(previous, _dialogs.Resolve);
        if (result == null) return "辞書の適用を取り消しました。列設定は変更していません。";
        int applied = previous.Zip(result).Count(pair => pair.First != pair.Second);
        if (applied == 0) return "適用による変更はありません。";
        _work.ApplyGroup(result, group.Name);
        return $"辞書から {applied:N0} 列に適用しました。保持する列と変換後の値を確認してください。";
    }
}
