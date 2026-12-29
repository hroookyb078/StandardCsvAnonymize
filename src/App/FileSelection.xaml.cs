using System.Windows;
using System.Windows.Controls;

namespace StandardCsvAnonymize.App;

public partial class FileSelection : UserControl
{
    public FileSelection() => InitializeComponent();

    internal void Display(string kind, string[] selected)
    {
        Names.ItemsSource = selected.Length > 1 ? selected : null;
        Title.Text = $"{selected.Length:N0} 件の{kind}を選択中";
        RemoveFiles.Content = $"選択した {selected.Length:N0} 件を削除…";
        Visibility = selected.Length > 1 ? Visibility.Visible : Visibility.Collapsed;
    }
}
