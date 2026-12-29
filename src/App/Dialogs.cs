using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using StandardCsvAnonymize.Core;
using StandardCsvAnonymize.Infrastructure;
using Microsoft.Win32;

namespace StandardCsvAnonymize.App;

internal interface IDialogs
{
    string? Choose(FileDialog dialog);
    string? ChooseFolder(string title = "CSV のフォルダを開く");
    void ShowInExplorer(FolderEntry entry);
    void CopyPath(string path);
    void OpenEditor(string path);
    string? AskName(string title, string initial, string? message = null, bool group = false);
    bool ApplyGroup(GroupResolution review);
    RuleChoice? Resolve(GroupConflict conflict);
    bool Confirm(string message, string title);
    void Notify(string message, string title, MessageBoxImage icon);
}

internal sealed class Dialogs(Window owner, Func<Layout[]> layouts) : IDialogs
{
    private bool ShowPicker(CommonItemDialog dialog)
    {
        try
        {
            // Do not ask the shell to reopen an unchecked, previously used SMB location.
            if (string.IsNullOrEmpty(dialog.InitialDirectory))
                dialog.InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile,
                    Environment.SpecialFolderOption.DoNotVerify);
            return dialog.ShowDialog(owner) == true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or COMException or
            System.ComponentModel.Win32Exception or ArgumentException)
        {
            Notify("場所を開けません。接続先とアクセス権を確認して、もう一度選択してください。", "場所の選択", MessageBoxImage.Warning);
            return false;
        }
    }

    public string? Choose(FileDialog dialog) => ShowPicker(dialog) ? dialog.FileName : null;

    public string? ChooseFolder(string title = "CSV のフォルダを開く")
    {
        var dialog = new OpenFolderDialog { Title = title, AddToRecent = false };
        return ShowPicker(dialog) ? dialog.FolderName : null;
    }

    public void CopyPath(string path) => Clipboard.SetText(path);

    public void OpenEditor(string path)
    {
        // Pass an absolute JSON document to its registered Windows handler, never a command line.
        if (!Path.IsPathFullyQualified(path) || !path.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            throw new UserError("JSON ファイルを選択してください。");
        using var process = Process.Start(new ProcessStartInfo(path) { UseShellExecute = true, Verb = "open" });
    }

    public void ShowInExplorer(FolderEntry entry)
    {
        if (entry.IsFolder)
        {
            if (!Directory.Exists(entry.FullPath)) throw new DirectoryNotFoundException();
            string explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
            using var process = Process.Start(new ProcessStartInfo(explorer)
            {
                UseShellExecute = false, ArgumentList = { entry.FullPath }
            });
            return;
        }

        // Select the file in its parent without executing it or parsing its name as a command line.
        Marshal.ThrowExceptionForHR(SHParseDisplayName(entry.FullPath, 0, out var item, 0, out _));
        try { Marshal.ThrowExceptionForHR(SHOpenFolderAndSelectItems(item, 0, 0, 0)); }
        finally { Marshal.FreeCoTaskMem(item); }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SHParseDisplayName(string name, nint context, out nint item, uint flags, out uint attributes);

    [DllImport("shell32.dll", ExactSpelling = true)]
    private static extern int SHOpenFolderAndSelectItems(nint item, uint count, nint children, uint flags);

    public bool Confirm(string message, string title) => MessageBox.Show(owner, message, title,
        MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;

    public void Notify(string message, string title, MessageBoxImage icon) =>
        MessageBox.Show(owner, message, title, MessageBoxButton.OK, icon);

    public bool ApplyGroup(GroupResolution review) =>
        new GroupReviewWindow(review) { Owner = owner }.ShowDialog() == true;

    public RuleChoice? Resolve(GroupConflict conflict)
    {
        var dialog = new GroupReviewWindow(conflict) { Owner = owner };
        return dialog.ShowDialog() == true ? dialog.Selection : null;
    }

    public string? AskName(string title, string initial, string? message, bool group = false)
    {
        var input = new TextBox { Text = initial, MaxLength = 80, Margin = new Thickness(0, 8, 0, 18) };
        var ok = new Button { Content = group ? "名前を付けて保存" : "保存", Style = (Style)owner.FindResource("Primary"), IsDefault = true, MinWidth = 80 };
        var cancel = new Button { Content = "キャンセル", IsCancel = true, Margin = new Thickness(0, 0, 8, 0) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(cancel);
        buttons.Children.Add(ok);
        var panel = new StackPanel { Margin = new Thickness(22) };
        panel.Children.Add(new TextBlock { Text = message ?? "レイアウト名", TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(input);
        panel.Children.Add(buttons);
        var window = new Window
        {
            Owner = owner, Title = title, Width = 440, SizeToContent = SizeToContent.Height, ShowInTaskbar = false,
            ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = panel, FontFamily = owner.FontFamily, FontSize = owner.FontSize, Background = owner.Background
        };
        window.Loaded += (_, _) => { input.Focus(); input.SelectAll(); };
        ok.Click += (_, _) =>
        {
            try
            {
                if (group) GroupStore.ValidateName(input.Text.Trim());
                else Layout.ValidateName(input.Text.Trim());
                if (!group && layouts().Any(l => string.Equals(l.Name, input.Text.Trim(), StringComparison.OrdinalIgnoreCase)))
                    throw new UserError("同じ名前の設定があります。別のレイアウト名を入力してください。");
                window.DialogResult = true;
            }
            catch (UserError ex)
            {
                MessageBox.Show(window, ex.Message, group ? "辞書名" : "レイアウト名", MessageBoxButton.OK, MessageBoxImage.Warning);
                input.Focus();
            }
        };
        return window.ShowDialog() == true ? input.Text.Trim() : null;
    }
}
