using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using StandardCsvAnonymize.Infrastructure;

namespace StandardCsvAnonymize.App;

public partial class FolderExplorer : UserControl
{
    internal sealed class Node(FolderEntry? item, string placeholder = "") : INotifyPropertyChanged
    {
        public FolderEntry? Item { get; } = item;
        public string Name => Item?.Name ?? placeholder;
        public bool IsItem => Item != null;
        public Node[]? Children { get; private set; } = item?.IsFolder == true ? [new(null, "読み込み中…")] : null;
        public bool Loading { get; private set; }
        private bool _loaded, _expanded, _selected;
        public bool Expanded
        {
            get => _expanded;
            set { if (_expanded == value) return; _expanded = value; PropertyChanged?.Invoke(this, new(nameof(Expanded))); }
        }
        public bool Selected
        {
            get => _selected;
            set { if (_selected == value) return; _selected = value; PropertyChanged?.Invoke(this, new(nameof(Selected))); }
        }
        public event PropertyChangedEventHandler? PropertyChanged;

        public async Task Read(StorageAccess storage, string root, CancellationToken token)
        {
            if (_loaded || Loading || Item is not { IsFolder: true }) return;
            Loading = true;
            try
            {
                var children = await storage.ReadAsync(Item.FullPath, cancellation =>
                {
                    FolderCatalog.CheckEntry(root, Item.FullPath);
                    return FolderCatalog.List(Item.FullPath, cancellation).Select(x => new Node(x)).ToArray();
                }, token);
                token.ThrowIfCancellationRequested();
                Children = children.Length == 0 ? [new(null, "空のフォルダです")] : children;
                _loaded = true;
            }
            catch (Exception ex) when (ex is StorageException or UnauthorizedAccessException or IOException or ArgumentException)
            {
                Children = [new(null, "読み込めません。再展開で再試行")];
                throw;
            }
            finally
            {
                Loading = false;
                PropertyChanged?.Invoke(this, new(nameof(Children)));
            }
        }
    }

    internal event Action<string>? FolderRequested;
    internal event Action<string>? FileRequested;
    internal event Action<string>? Report;
    internal event Action<string>? Failed;
    internal StorageAccess Storage { private get; set; } = null!;
    internal IDialogs Dialogs { private get; set; } = null!;
    private CancellationTokenSource? _lifetime;
    internal Node? Root { get; private set; }
    private Node? _pressed;

    public FolderExplorer()
    {
        InitializeComponent();
    }

    internal async Task OpenFolder(string path, CancellationToken token)
    {
        var directory = new DirectoryInfo(path);
        var root = new Node(new(directory.Name, directory.FullName, true)) { Expanded = true };
        try { await root.Read(Storage, directory.FullName, token); }
        catch (StorageException)
        {
            if (string.Equals(Root?.Item?.FullPath, directory.FullName, StringComparison.OrdinalIgnoreCase)) Clear();
            throw;
        }
        Clear();
        _lifetime = new();
        Root = root;
        Tree.ItemsSource = new[] { root };
        Visibility = Visibility.Visible;
    }

    internal void Clear()
    {
        _lifetime?.Cancel();
        _lifetime?.Dispose();
        _lifetime = null;
        Root = _pressed = null;
        Tree.ItemsSource = null;
        Visibility = Visibility.Collapsed;
    }

    private void HidePane(object sender, RoutedEventArgs e) => Clear();

    private void Reload(object sender, RoutedEventArgs e)
    {
        if (Root?.Item is { } folder) FolderRequested?.Invoke(folder.FullPath);
    }

    private async void ExpandNode(object sender, RoutedEventArgs e)
    {
        if (sender != e.OriginalSource || _lifetime == null || Root?.Item == null ||
            sender is not TreeViewItem { DataContext: Node node }) return;
        var token = _lifetime.Token;
        try { await node.Read(Storage, Root.Item.FullPath, token); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (StorageException ex)
        {
            if (!token.IsCancellationRequested) Failed?.Invoke(ex.Message + "\nフォルダーを展開し直すか、別の場所を選択してください。");
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or ArgumentException)
        {
            if (!token.IsCancellationRequested) Report?.Invoke("フォルダを読み込めません。場所とアクセス権を確認してください。");
        }
    }

    private void SelectItem(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: Node node } header) return;
        _pressed = e.ChangedButton == MouseButton.Left && e.ClickCount == 1 ? node : null;
        var parent = VisualTreeHelper.GetParent(header);
        while (parent != null && parent is not TreeViewItem) parent = VisualTreeHelper.GetParent(parent);
        (parent as TreeViewItem)?.Focus();
        node.Selected = true;
        e.Handled = true;
    }

    private void OpenItem(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: Node node } && node == _pressed) Activate(node);
        _pressed = null;
        e.Handled = true;
    }

    private void TreeKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || Tree.SelectedItem is not Node node) return;
        if (!e.IsRepeat) Activate(node);
        e.Handled = true;
    }

    private void OpenSelected(object sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { DataContext: Node node }) Activate(node, true);
    }

    internal void Activate(Node node, bool expandOnly = false)
    {
        if (node.Item is not { } item) return;
        if (item.IsFolder) node.Expanded = expandOnly || !node.Expanded;
        else if (item.CanOpen) FileRequested?.Invoke(item.FullPath);
        else Report?.Invoke("CSV ファイルを選択してください。その他のファイルは右クリックで場所を確認できます。");
    }

    private async void ShowSelected(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem { DataContext: Node { Item: { } item } }) return;
        if (Root?.Item is not { } root || _lifetime == null) return;
        var token = _lifetime.Token;
        try
        {
            await Storage.ReadAsync(item.FullPath, cancellation =>
            {
                FolderCatalog.CheckEntry(root.FullPath, item.FullPath);
                cancellation.ThrowIfCancellationRequested();
                Dialogs.ShowInExplorer(item);
                return true;
            }, token);
        }
        catch (StorageException ex) { if (!token.IsCancellationRequested) Failed?.Invoke(ex.Message); }
        catch (Exception)
        {
            if (!token.IsCancellationRequested) Report?.Invoke("エクスプローラーで表示できません。フォルダを再読み込みしてください。");
        }
    }

    private void CopySelected(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem { DataContext: Node { Item: { } item } }) return;
        try
        {
            Dialogs.CopyPath(item.FullPath);
            Report?.Invoke("パスをクリップボードにコピーしました。共有前に内容を確認してください。");
        }
        catch (Exception) { Report?.Invoke("パスをコピーできません。もう一度お試しください。"); }
    }
}
