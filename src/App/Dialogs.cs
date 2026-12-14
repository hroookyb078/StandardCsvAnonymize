using System.Windows;
using System.Windows.Controls;
using StandardCsvAnonymize.Core;
using Microsoft.Win32;

namespace StandardCsvAnonymize.App;

internal interface IDialogs
{
    string? Choose(FileDialog dialog);
    string? AskName(string title, string initial, string? message = null);
    bool Confirm(string message, string title);
    void Notify(string message, string title, MessageBoxImage icon);
}

internal sealed class Dialogs(Window owner, Func<Layout[]> layouts) : IDialogs
{
    public string? Choose(FileDialog dialog) => dialog.ShowDialog(owner) == true ? dialog.FileName : null;

    public bool Confirm(string message, string title) => MessageBox.Show(owner, message, title,
        MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;

    public void Notify(string message, string title, MessageBoxImage icon) =>
        MessageBox.Show(owner, message, title, MessageBoxButton.OK, icon);

    public string? AskName(string title, string initial, string? message)
    {
        var input = new TextBox { Text = initial, MaxLength = 80, Margin = new Thickness(0, 8, 0, 18) };
        var ok = new Button { Content = "保存", Style = (Style)owner.FindResource("Primary"), IsDefault = true, MinWidth = 80 };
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
                Layout.ValidateName(input.Text.Trim());
                if (layouts().Any(l => string.Equals(l.Name, input.Text.Trim(), StringComparison.OrdinalIgnoreCase)))
                    throw new UserError("同じ名前の設定があります。別のレイアウト名を入力してください。");
                window.DialogResult = true;
            }
            catch (UserError ex)
            {
                MessageBox.Show(window, ex.Message, "レイアウト名", MessageBoxButton.OK, MessageBoxImage.Warning);
                input.Focus();
            }
        };
        return window.ShowDialog() == true ? input.Text.Trim() : null;
    }
}
