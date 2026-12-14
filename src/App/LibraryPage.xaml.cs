using System.Windows;
using System.Windows.Controls;
using StandardCsvAnonymize.Core;

namespace StandardCsvAnonymize.App;

public partial class LibraryPage : UserControl
{
    public event Action<Layout>? ApplyRequested;
    public event Action<Layout>? DuplicateRequested;
    public event Action<Layout>? RenameRequested;
    public event Action<Layout>? ExportRequested;
    public event Action<Layout>? DeleteRequested;
    public event Action? ImportRequested;
    public event Action? RefreshRequested;

    private LayoutView[] _all = [];
    private Layout? Selected => (List.SelectedItem as LayoutView)?.Layout;

    public LibraryPage() => InitializeComponent();

    public void Populate(LayoutView[] items, string warning, bool loaded, Guid? select = null)
    {
        _all = items;
        Warning.Text = warning;
        UseButton.IsEnabled = loaded;
        if (select != null) Find.Clear();
        ShowList(select ?? Selected?.Id);
    }

    private void Filter(object sender, TextChangedEventArgs e) => ShowList(Selected?.Id);

    private void ShowList(Guid? select)
    {
        var visible = _all.Where(v => v.Name.Contains(Find.Text, StringComparison.CurrentCultureIgnoreCase)).ToArray();
        List.ItemsSource = visible;
        List.SelectedItem = visible.FirstOrDefault(v => v.Layout.Id == select) ?? visible.FirstOrDefault();
        if (List.SelectedItem != null) List.ScrollIntoView(List.SelectedItem);
        Empty.Visibility = visible.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        Display();
    }

    private void Choose(object sender, SelectionChangedEventArgs e) => Display();

    private void Display()
    {
        var layout = Selected;
        Details.Visibility = layout == null ? Visibility.Collapsed : Visibility.Visible;
        NameLabel.Text = layout?.Name;
        Columns.ItemsSource = layout?.Columns.Select(c =>
            new FieldView(c.Index, new(c.Header, c.ToRule(), Origin.Exact), null)).ToArray();
    }

    private void Use(object sender, RoutedEventArgs e) => ApplyRequested?.Invoke(Selected!);
    private void Copy(object sender, RoutedEventArgs e) => DuplicateRequested?.Invoke(Selected!);
    private void Rename(object sender, RoutedEventArgs e) => RenameRequested?.Invoke(Selected!);
    private void Export(object sender, RoutedEventArgs e) => ExportRequested?.Invoke(Selected!);
    private void Delete(object sender, RoutedEventArgs e) => DeleteRequested?.Invoke(Selected!);
    private void Import(object sender, RoutedEventArgs e) => ImportRequested?.Invoke();
    private void Refresh(object sender, RoutedEventArgs e) => RefreshRequested?.Invoke();
}
