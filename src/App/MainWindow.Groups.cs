using System.IO;
using System.Windows;
using System.Windows.Controls;
using StandardCsvAnonymize.Core;
using StandardCsvAnonymize.Infrastructure;

namespace StandardCsvAnonymize.App;

public partial class MainWindow
{
    private GroupStore GroupFiles => new(_settings.LayoutFolder);
    internal MaskingGroup? CurrentGroup { get; private set; }
    private bool _listingGroups;

    private void UpdateGroupActions()
    {
        bool canApply = CurrentGroup != null && _work.Loaded && !Editor.HasDraft;
        NewGroup.IsEnabled = !Editor.HasDraft;
        ApplyGroup.IsEnabled = canApply && CurrentGroup!.Entries.Length > 0;
        SaveGroup.IsEnabled = canApply && _work.Fields.Any(f => !f.Pending);
        GroupInfo.Text = CurrentGroup == null
            ? "ヘッダーごとの設定を CSV 間で共有"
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
            var names = await Task.Run(store.Names);
            Groups.ItemsSource = new[] { new Choice<string>("", "グループを選択（なし）") }
                .Concat(names.Select(n => new Choice<string>(n, n))).ToArray();
            Groups.SelectedIndex = 0;
            if (selected != null && names.Contains(selected, StringComparer.Ordinal))
            {
                CurrentGroup = await Task.Run(() => store.Read(selected));
                Groups.SelectedValue = selected;
            }
        }
        finally { _listingGroups = false; }
        UpdateGroupActions();
    }

    private async void RefreshGroups(object sender, RoutedEventArgs e) =>
        await Execute("グループを再読み込み中", async (_, _) =>
        {
            await PopulateGroups(CurrentGroup?.Name);
            Status.Text = "グループ一覧を更新しました。現在の列設定は変更していません。";
        });

    private async void SelectGroup(object sender, SelectionChangedEventArgs e)
    {
        if (_listingGroups || !_started || _operation != null) return;
        if (Groups.SelectedValue is not string { Length: > 0 } name)
        {
            ClearGroup();
            Status.Text = "グループ選択を解除しました。現在の列設定は変更していません。";
            return;
        }
        await Execute("グループを読み込み中", async (_, _) =>
        {
            var store = GroupFiles;
            try { CurrentGroup = await Task.Run(() => store.Read(name)); }
            catch { ClearGroup(); throw; }
            Status.Text = _work.Loaded ? "グループを選択しました。「グループを適用」で現在の CSV にも使えます。" :
                "グループを選択しました。CSV を開くと一致するヘッダーを確認します。";
        });
    }

    private async void CreateGroup(object sender, RoutedEventArgs e)
    {
        if (Editor.HasDraft) return;
        int confirmed = _work.Fields.Count(f => !f.Pending);
        string note = confirmed == 0 ? "空のグループを作成します。" :
            $"現在の CSV の確定済み {confirmed} 列を登録します。保持の指定も含みます。";
        var name = _dialogs.AskName("マスキンググループに名前を付けて保存", "",
            note + "\nレイアウト保存先に「グループ名.group.json」を保存します。\nヘッダーと固定値に個人情報を含めないでください。\n\nグループ名", true);
        if (name == null) return;
        await Execute("グループを作成中", async (_, _) =>
        {
            var created = MaskingGroup.Create(name).Merge(_work.Plan(), _dialogs.Resolve);
            if (created == null) { Status.Text = "グループの作成を取り消しました。"; return; }
            var store = GroupFiles;
            await Task.Run(() => store.Save(created));
            await PopulateGroups(created.Name);
            _work.GroupSaved(created);
            Status.Text = $"グループに {created.Entries.Length:N0} 項目を保存しました。レイアウトは変更していません。";
        });
    }

    private async void SaveGroupClick(object sender, RoutedEventArgs e)
    {
        if (CurrentGroup is not { } group || Editor.HasDraft || !_work.Loaded) return;
        await Execute("グループを更新中", async (_, _) =>
        {
            var store = GroupFiles;
            await Task.Run(() => store.CheckCurrent(group));
            var updated = group.Merge(_work.Plan(), _dialogs.Resolve);
            if (updated == null) { Status.Text = "更新を取り消しました。グループは変更していません。"; return; }
            if (updated == group) { Status.Text = "追加・変更する項目はありません。"; return; }
            int added = updated.Entries.Length - group.Entries.Length;
            int changed = group.Entries.Zip(updated.Entries).Count(pair => pair.First != pair.Second);
            if (!Confirm($"「{group.Name}」に {added} 項目を追加、{changed} 項目を更新します。\n" +
                "保持を含む確定済みの設定を保存します。ヘッダーや固定値に個人情報がないことを確認しましたか？",
                "グループを保存")) return;
            await Task.Run(() => store.Save(updated, group));
            CurrentGroup = updated;
            _work.GroupSaved(updated);
            Status.Text = $"グループを保存しました。追加 {added} 項目、更新 {changed} 項目。レイアウトは変更していません。";
        });
    }

    private async void ApplyGroupClick(object sender, RoutedEventArgs e)
    {
        if (!_work.Loaded || Editor.HasDraft || CurrentGroup == null) return;
        await Execute("グループを確認中", async (_, _) =>
        {
            var result = await TryGroup();
            if (result == null) { Status.Text = "グループは適用していません。"; return; }
            BuildTable((Fields.SelectedItem as FieldView)?.Number);
            ShowPreview();
            Status.Text = result;
        });
    }

    private async Task<string?> TryGroup()
    {
        if (CurrentGroup is not { } group || _work.Data == null) return null;
        var store = GroupFiles;
        try { await Task.Run(() => store.CheckCurrent(group)); }
        catch (Exception ex) when (ex is UserError or UnauthorizedAccessException or IOException)
        {
            ClearGroup();
            return "選択中のグループが変更されたか、読み込めませんでした。再読み込みして選択し直してください。";
        }
        var headers = _work.Data.Headers;
        if (group.Entries.Length == 0) return "選択中のグループは空です。列を設定したら「グループを保存」を押してください。";
        if (group.Match(headers).Columns == 0) return "グループに一致するヘッダーがありません。現在の列設定は変更していません。";
        if (!_dialogs.ApplyGroup(group, headers)) return null;
        var previous = _work.Plan();
        var result = group.Apply(previous, _dialogs.Resolve);
        if (result == null) return "グループの適用を取り消しました。列設定は変更していません。";
        int applied = previous.Zip(result).Count(pair => pair.First != pair.Second);
        if (applied == 0) return "適用による変更はありません。";
        _work.ApplyGroup(result);
        return $"グループから {applied:N0} 列に適用しました。保持する列と変換後の値を確認してください。";
    }
}
