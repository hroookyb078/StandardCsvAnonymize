using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using StandardCsvAnonymize.Core;
using StandardCsvAnonymize.Infrastructure;
using Microsoft.Win32;

namespace StandardCsvAnonymize.App;

public partial class MainWindow : Window
{
    private readonly Workspace _work = new();
    private Preferences _settings = Preferences.Default;
    private LayoutStore Store => new(_settings.LayoutFolder);
    private Library _library = new([], 0);
    private CancellationTokenSource? _operation;
    private bool _changing;
    private bool _started;
    private CsvEncoding _input;

    private readonly IDialogs _dialogs;

    public MainWindow() : this(null) { }

    internal MainWindow(string? profile, IDialogs? dialogs = null, StorageAccess? storage = null, string? executableFolder = null)
    {
        _storage = storage ?? new();
        _executableFolder = profile == null ? AppContext.BaseDirectory : executableFolder;
        _profile = _local = new(profile ?? Preferences.Root);
        _settings = _profile.Defaults;
        _dialogs = dialogs ?? new Dialogs(this, () => _library.Layouts);
        InitializeComponent();
        SetTabOrder(false);
        foreach (var table in new DataGrid[] { Fields, LibraryPanel.Columns, DictionaryPanel.Entries, OptionsPanel.Names })
            table.PreviewKeyDown += GridTab;
        Folders.Dialogs = _dialogs;
        Folders.Storage = _storage;
        Folders.Failed += Warn;
        OptionsPanel.Dialogs = _dialogs;
        Folders.Browse.Click += ChooseFolder;
        Folders.Report += message => Status.Text = message;
        Folders.FileRequested += path => Open(path, _settings.InputEncoding, Folders.Root?.Item?.FullPath);
        Folders.FolderRequested += OpenFolder;
        Editor.Session = _work.Key;
        FieldsPanel.IsVisibleChanged += (_, _) => { if (!FieldsPanel.IsVisible) CancelSampleRead(); };
        SampleInput.TextChanged += (_, _) => { if (SampleInput.IsKeyboardFocused) CancelSampleRead(); };
        Closed += (_, _) =>
        {
            CancelSampleRead();
            PreviewPanel.ShowDocument(null, PreviewMode.Fields, _storage, false);
            Folders.Clear();
            Editor.ClearSecret();
            _work.Dispose();
        };
        DataContext = _work;
        Shell.IsEnabled = false;
        Width = Math.Min(Width, SystemParameters.WorkArea.Width);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height);
        InputCode.ItemsSource = OptionsPage.Inputs;
        OutputCode.ItemsSource = OptionsPage.Outputs;
        OutputLine.ItemsSource = OptionsPage.Endings;
        Editor.Submitted += Commit;
        Editor.ReasonSubmitted += UpdateReasons;
        Editor.DraftChanged += RefreshActions;
        Editor.RevertRequested += () =>
        {
            Editor.SelectFields(Selection());
            RefreshActions();
        };
        LibraryPanel.Session = _work.Key;
        LibraryPanel.ConfirmDiscard = () => Confirm("保存していないレイアウト項目があります。入力を破棄して続けますか？", "レイアウトの項目を編集中");
        LibraryPanel.SaveRequested += SaveLayoutColumn;
        LibraryPanel.ApplyRequested += Apply;
        LibraryPanel.DuplicateRequested += l => CopyLayout(l, false);
        LibraryPanel.RenameRequested += l => CopyLayout(l, true);
        LibraryPanel.ExportRequested += ExportLayout;
        LibraryPanel.DeleteRequested += DeleteLayout;
        LibraryPanel.List.FileRequested += FileCommand;
        DictionaryPanel.List.FileRequested += FileCommand;
        LibraryPanel.RefreshRequested += RefreshLibrary;
        LibraryPanel.ImportRequested += ImportLayout;
        DictionaryPanel.SelectionRequested += name => Groups.SelectedValue = name;
        DictionaryPanel.RefreshButton.Click += RefreshGroups;
        DictionaryPanel.NewGroup.Click += CreateGroup;
        DictionaryPanel.WorkButton.Click += (_, _) => WorkTab.IsChecked = true;
        DictionaryPanel.CopyButton.Click += CopyGroup;
        DictionaryPanel.RenameButton.Click += CopyGroup;
        DictionaryPanel.DeleteRequested += DeleteGroup;
        DictionaryPanel.Session = _work.Key;
        DictionaryPanel.ConfirmDiscard = () => Confirm("保存していない辞書項目があります。入力を破棄して続けますか？", "辞書の項目を編集中");
        DictionaryPanel.EntryEditor.SaveRequested += SaveDictionaryEntry;
        DictionaryPanel.EntryEditor.BatchSaveRequested += SaveDictionaryBatch;
        DictionaryPanel.EntryEditor.DraftChanged += UpdateDictionaryCommands;
        DictionaryPanel.RemoveEntry.Click += RemoveGroupEntry;
        DictionaryPanel.ImportButton.Click += ImportGroup;
        DictionaryPanel.ExportButton.Click += ExportGroup;
        OptionsPanel.SaveRequested += SavePreferences;
        OptionsPanel.ImportRequested += ImportPersonalItems;
        OptionsPanel.ExportRequested += ExportPersonalItems;
        OptionsPanel.DistributeRequested += DistributeSettings;
        OptionsPanel.Confirm = message => Confirm(message);
    }

    private async void Started(object sender, RoutedEventArgs e)
    {
        if (_started) return;
        _started = true;
        await Execute("設定とレイアウトを読み込み中", (_, _) => InitializeSettings(), loading: true);
    }

    internal static string Explain(Exception ex) => ex switch
    {
        UserError error => error.Message,
        StorageException error => error.Message,
        UnauthorizedAccessException => "アクセスが拒否されました。ファイルの権限と読み取り専用の指定を確認してください。",
        DirectoryNotFoundException => "フォルダーがありません。保存先を確認してください。",
        FileNotFoundException => "ファイルが見つかりません。選択し直してください。",
        PathTooLongException => "パスが長すぎます。短いパスを選択してください。",
        IOException => "ファイルを読み書きできません。ほかのアプリでの使用状況、保存先、空き容量を確認してください。",
        _ => "処理中に予期しないエラーが発生しました。設定とファイルの形式を確認してください。"
    };

    private void Warn(string text)
    {
        Status.Text = text.Replace('\n', ' ');
        _dialogs.Notify(text, "処理できませんでした", MessageBoxImage.Warning);
    }

    private bool Confirm(string message, string title = "確認") => _dialogs.Confirm(message, title);

    private bool CanDiscard() => ((!_work.Dirty && !Editor.HasDraft) ||
        Confirm("保存していない列設定があります。変更を破棄して続けますか？")) &&
        DictionaryPanel.MayLeave() && LibraryPanel.MayLeave();

    private async Task Execute(string stage,
        Func<IProgress<ProgressInfo>, CancellationToken, Task> operation, bool cancellable = false, bool loading = false)
    {
        if (_operation != null) return;
        CancelSampleRead();
        using var source = new CancellationTokenSource();
        _operation = source;
        Stage.Text = stage;
        Counts.Text = "";
        Progress.IsIndeterminate = true;
        Progress.Value = 0;
        var previousFocus = Shell.IsKeyboardFocusWithin ? Keyboard.FocusedElement as UIElement : null;
        Shell.IsHitTestVisible = false;
        if (!loading) Shell.IsEnabled = false;
        Shade.Visibility = Show(!loading);
        // Short reads should not flash a modal card or repaint all the controls as disabled.
        ProgressCard.Visibility = Show(!loading);
        DispatcherTimer? delay = null;
        if (loading)
        {
            delay = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
            delay.Tick += (sender, _) =>
            {
                ((DispatcherTimer)sender!).Stop();
                if (_operation != source || (cancellable && Cancel.Visibility != Visibility.Visible)) return;
                ProgressCard.Visibility = Visibility.Visible;
                if (Cancel.IsVisible) Cancel.Focus();
            };
            delay.Start();
        }
        Busy.Visibility = Visibility.Visible;
        if (loading) Busy.Focus();
        Cancel.Visibility = Show(cancellable);
        Cancel.IsEnabled = true;
        if (cancellable && !loading) Cancel.Focus();
        var progress = new Progress<ProgressInfo>(value =>
        {
            if (_operation != source || source.IsCancellationRequested) return;
            Stage.Text = value.Stage;
            Progress.IsIndeterminate = false;
            Progress.Value = value.Percent;
            Counts.Text = $"{value.Rows:N0} 行　　{value.Percent}%";
        });
        try { await operation(progress, source.Token); }
        catch (OperationCanceledException)
        {
            Status.Text = "処理をキャンセルしました。ファイルは変更していません。";
        }
        catch (StorageException ex) { Warn(await StorageWarning(ex)); }
        catch (Exception ex) { Warn(Explain(ex)); }
        finally
        {
            delay?.Stop();
            _operation = null;
            Busy.Visibility = Visibility.Collapsed;
            Shell.IsEnabled = true;
            Shell.IsHitTestVisible = true;
            RefreshActions();
            if (loading && previousFocus is { IsVisible: true, IsEnabled: true, Focusable: true })
                previousFocus.Focus();
        }
    }

    private void Abort(object? sender, RoutedEventArgs? e)
    {
        if (_operation == null || Cancel.Visibility != Visibility.Visible) return;
        _operation.Cancel();
        Cancel.IsEnabled = false;
        Stage.Text = "キャンセル中…";
    }

    private void WindowClosing(object? sender, CancelEventArgs e)
    {
        if (_operation != null)
        {
            e.Cancel = true;
            Abort(null, null);
        }
        else e.Cancel = !CanDiscard() || (_started && OptionsPanel.IsChanged(_settings) &&
            !Confirm("保存していないアプリ設定があります。変更を破棄して終了しますか？"));
    }

    private void KeyPressed(object sender, KeyEventArgs e)
    {
        if (_operation != null)
        {
            if (e.Key == Key.Escape) Abort(null, null);
            e.Handled = !Cancel.IsKeyboardFocused || e.Key is not (Key.Space or Key.Enter);
            return;
        }
        if ((LibraryTab.IsChecked == true && LibraryPanel.Shortcut(e.Key, Keyboard.Modifiers)) ||
            (DictionaryTab.IsChecked == true && DictionaryPanel.Shortcut(e.Key, Keyboard.Modifiers)))
        {
            e.Handled = true;
            return;
        }
        if (e.Key == Key.F6 && Keyboard.Modifiers == ModifierKeys.None)
        {
            if (!e.IsRepeat) ToggleTabOrder(sender, e);
        }
        else if (e.Key == Key.F1) Help(sender, e);
        else if (LibraryTab.IsChecked == true && e.Key == Key.S && Keyboard.Modifiers == ModifierKeys.Control)
            LibraryPanel.RequestSave();
        else if (DictionaryTab.IsChecked == true && e.Key == Key.S && Keyboard.Modifiers == ModifierKeys.Control)
            DictionaryPanel.EntryEditor.RequestSave();
        else if (PreviewPanel.IsVisible && Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift) &&
            e.Key == Key.L) PreviewPanel.FilterBar.Reset();
        else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.O) OpenCsv(sender, e);
        else if (Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift) && e.Key == Key.O) ChooseFolder(sender, e);
        else if (WorkTab.IsChecked == true && _work.Loaded && Keyboard.Modifiers == ModifierKeys.Control)
        {
            if (PreviewPanel.IsVisible && PreviewPanel.Shortcut(e.Key))
            {
                e.Handled = true;
                return;
            }
            switch (e.Key)
            {
                case Key.S when SaveNew.IsEnabled: NewLayout(sender, e); break;
                case Key.W: CloseCsv(sender, e); break;
                case Key.F: FieldsTab.IsChecked = true; Search.Focus(); Search.SelectAll(); break;
                case Key.G when FieldsPanel.IsVisible && SampleInput.IsEnabled:
                    CancelSampleRead();
                    SampleInput.Focus();
                    SampleInput.SelectAll();
                    break;
                case Key.Enter when Run.IsEnabled: ExportCsv(sender, e); break;
                default: return;
            }
        }
        else return;
        e.Handled = true;
    }

    private static Visibility Show(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;

    private void Navigate(object sender, RoutedEventArgs e)
    {
        if (!_started) return;
        if (LibraryTab.IsChecked != true && !LibraryPanel.MayLeave())
        {
            LibraryTab.IsChecked = true;
            return;
        }
        if (DictionaryTab.IsChecked != true && !DictionaryPanel.MayLeave())
        {
            DictionaryTab.IsChecked = true;
            return;
        }
        if (DictionaryPanel.IsVisible && DictionaryTab.IsChecked != true) DictionaryPanel.EntryEditor.ClearTrials();
        WorkPage.Visibility = Show(WorkTab.IsChecked == true);
        LibraryPanel.Visibility = Show(LibraryTab.IsChecked == true);
        DictionaryPanel.Visibility = Show(DictionaryTab.IsChecked == true);
        OptionsPanel.Visibility = Show(SettingsTab.IsChecked == true);
    }

    private void ShowOpenMenu(object sender, RoutedEventArgs e)
    {
        if (_operation != null) return;
        var menu = OpenAnother.ContextMenu!;
        menu.PlacementTarget = OpenAnother;
        menu.IsOpen = true;
    }

    private void ChooseFolder(object sender, RoutedEventArgs e)
    {
        if (_operation != null) return;
        if (_dialogs.ChooseFolder() is { } path) OpenFolder(path);
    }

    private async void OpenFolder(string path) =>
        await Execute("フォルダを読み込み中", async (_, token) =>
        {
            await Folders.OpenFolder(path, token);
            WorkTab.IsChecked = true;
            Status.Text = "フォルダ名で展開・折りたたみ、CSV ファイル名で開きます。右クリックで場所の確認やパスのコピーができます。";
        }, cancellable: true, loading: true);

    private void OpenCsv(object sender, RoutedEventArgs e)
    {
        if (_operation != null) return;
        var dialog = new OpenFileDialog { Title = "ヘッダー付き CSV を開く", Filter = "CSV ファイル (*.csv)|*.csv", AddToRecent = false };
        if (_dialogs.Choose(dialog) is { } path) Open(path, _settings.InputEncoding);
    }

    private void ReloadCsv(object sender, RoutedEventArgs e) => Open(_work.Data!.Path, (CsvEncoding)InputCode.SelectedValue);

    private void DragFile(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
        e.Effects = _operation == null && e.Data.GetData(DataFormats.FileDrop) is string[] { Length: 1 }
            ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void DropFile(object sender, DragEventArgs e)
    {
        if (_operation == null && e.Data.GetData(DataFormats.FileDrop) is string[] { Length: 1 } paths)
            Open(paths[0], _settings.InputEncoding);
        e.Handled = true;
    }

    private async void Open(string path, CsvEncoding code, string? folderRoot = null)
    {
        if (_operation != null) return;
        if (!string.Equals(Path.GetExtension(path), ".csv", StringComparison.OrdinalIgnoreCase))
        {
            Warn("拡張子が .csv のファイルを選択してください。");
            return;
        }
        if (!CanDiscard()) return;
        await Execute("CSV を検証中", async (progress, token) =>
        {
            int sampleSize = _settings.SampleSize;
            var data = await _storage.ReadAsync(path, cancellation =>
            {
                if (folderRoot != null) FolderCatalog.CheckEntry(folderRoot, path);
                return CsvService.Inspect(path, code, sampleSize, progress, cancellation);
            }, token);
            token.ThrowIfCancellationRequested();
            // A different instance may have edited, deleted or added a matching layout.
            // Never restore from a stale cache if the library is unavailable.
            var store = Store;
            Library library;
            bool unavailable = false;
            try { library = await _storage.ReadAsync(_settings.LayoutFolder, store.Read, token); }
            catch (StorageException ex)
            {
                Warn(await UseDefaultLibrary(ex));
                library = _library;
                unavailable = true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                library = new([], 0);
                unavailable = true;
            }
            token.ThrowIfCancellationRequested();
            _library = library;
            var matches = _library.Layouts.Where(l => l.Matches(data.Headers)).ToArray();
            var exact = _settings.AutoApply && matches.Length == 1 ? matches[0] : null;
            _work.Load(data, exact);
            _input = code;
            InputCode.SelectedValue = code;
            OutputCode.SelectedValue = _settings.OutputEncoding;
            OutputLine.SelectedValue = _settings.OutputEnding;
            WorkTab.IsChecked = true;
            Cancel.Visibility = Visibility.Collapsed;
            ProgressCard.Visibility = Visibility.Collapsed;
            // Refresh both the filename and the displayed rows before asking about a dictionary.
            ResetFields();
            RenderLibrary(matches.Length == 1 ? matches[0].Id : null);
            var beforeGroup = _work.Fields;
            var groupStatus = exact == null && !unavailable ? await TryGroup() : null;
            if (_work.Fields != beforeGroup) BuildTable();
            Status.Text = matches.Length switch
            {
                0 => "各列に処理を設定してください。保存済みレイアウトを選び、テンプレートとして適用することもできます。",
                1 when exact != null => "列名と順序が一致する設定を復元しました。保持する列と変換後の値を確認してください。",
                1 => "一致する設定があります。自動適用はオフです。復元するには「適用」を押してください。",
                _ => $"{matches.Length} 件の設定が一致しました。レイアウトを選び「適用」を押してください。"
            };
            if (groupStatus != null) Status.Text = groupStatus;
            if (data.Rows == 0) Status.Text += "　ヘッダーのみの CSV です。データ行はありません。";
            if (unavailable) Status.Text = "レイアウト保存先を参照できません。列はすべて未設定です。アプリ設定を確認してください。";
            if (_library.Unreadable > 0) Status.Text += $"　読み込めない設定が {_library.Unreadable} 件あります。";
        }, cancellable: true, loading: true);
    }

    private void CloseCsv(object sender, RoutedEventArgs e)
    {
        if (_operation != null || !CanDiscard()) return;
        _work.Close();
        ResetFields();
        RenderLibrary();
        Status.Text = "CSV を閉じました。";
    }

    private async void ExportCsv(object sender, RoutedEventArgs e)
    {
        if (_work.Data is not { } data || !Run.IsEnabled) return;
        if (_input != (CsvEncoding)InputCode.SelectedValue)
        {
            Warn("入力文字コードが変更されています。「再読込」を押すか、元の選択に戻してください。");
            return;
        }
        await Execute("出力先を確認中", async (progress, token) =>
        {
            var inputState = await _storage.CheckAsync(data.Path, token);
            var dialog = new SaveFileDialog
            {
                Title = "マスキング済み CSV の出力先", Filter = "CSV ファイル (*.csv)|*.csv", DefaultExt = ".csv",
                FileName = Path.GetFileNameWithoutExtension(data.Path) + "_masked.csv",
                InitialDirectory = inputState == StorageState.Local ? Path.GetDirectoryName(data.Path) : null,
                OverwritePrompt = false, AddToRecent = false
            };
            if (_dialogs.Choose(dialog) is not { } path) return;
            if (!path.EndsWith(".csv", StringComparison.OrdinalIgnoreCase))
            {
                Warn("出力は拡張子 .csv のファイルを選択してください。");
                return;
            }

            var plan = _work.Plan();
            var options = new OutputOptions((CsvEncoding)OutputCode.SelectedValue, (LineEnding)OutputLine.SelectedValue);
            var destination = await _storage.ReadAsync(path, () => new Destination(path), token);
            string warning = destination.Exists ? "\n\n既存の出力ファイルを上書きします。" : "";
            if (_work.Kept == plan.Length) warning += "\n\nすべての列が「保持」です。マスキングされる列はありません。";
            var code = options.Encoding == CsvEncoding.Auto ? data.Encoding : options.Encoding;
            var ending = options.Ending == LineEnding.Auto ?
                (data.MixedEndings ? "入力と同じ（混在）" : data.FirstEnding.Caption()) : options.Ending.Caption();
            int partial = plan.Count(a => a.Rule.Method is Method.Partial or Method.ReplaceDigits or Method.RegexReplace
                or Method.TrimAddress or Method.RoundDate or Method.RoundNumber);
            var outputs = plan.Where(a => a.Rule.Method == Method.HmacSha256)
                .Select(a => a.Rule.Parameters.Hmac ?? HmacOutput.Default).Distinct().ToArray();
            if (outputs.Length > 0)
            {
                warning += "\n\nHMAC　" + string.Join("、", outputs.Take(3).Select(o => o.Describe())) +
                    (outputs.Length > 3 ? $" ほか {outputs.Length - 3} 種類" : "") +
                    "\n照合する列は鍵・形式・桁数を揃えてください。再起動すると鍵が変わります。";
                if (outputs.Any(o => o.Length < HmacOutput.Maximum(o.Format)))
                {
                    Stage.Text = "サンプルの HMAC 出力を確認中";
                    var collisions = await Task.Run(() => CsvService.HmacSampleCollisions(data, plan, _work.Key, token), token);
                    warning += "\n短い桁数では重複が起こり得ます。全件の一意性は保証されません。";
                    if (collisions.Length > 0)
                        warning += $"\n【重複あり】サンプルの {string.Join("、", collisions.Take(8))} 列目" +
                            (collisions.Length > 8 ? $" ほか {collisions.Length - 8} 列" : "") +
                            "で異なる元の値が同じ結果になりました。照合に使う場合は桁数を増やしてください。";
                }
                if (outputs.Any(o => o.Format == HmacFormat.Digits))
                    warning += "\n数字のみの列は、先頭の 0 や桁数を保つため文字列として取り込んでください。";
                if (outputs.Any(o => o.Format is HmacFormat.Letters or HmacFormat.Base64 or HmacFormat.Base64Url))
                    warning += "\n英字のみ・Base64・Base64URL の照合では大文字と小文字を区別してください。";
            }
            if (_work.Fields.Count(f => f.Personal && f.Keep) is > 0 and var risk)
                warning += $"\n\n個人情報の候補のうち {risk} 列を「保持」で出力します。";
            string message = $"{data.Rows:N0} 行 / {plan.Length:N0} 列　保持 {_work.Kept} 列　一部を残す処理 {partial} 列\n" +
                $"出力：{code.Caption()} / {ending}\n出力先：{destination.Path}\n\n" +
                "ヘッダーと保持列は元の内容を残します。変換後の値を確認しましたか？\n" +
                "表計算ソフトで数式として解釈される文字列は変更しません。" + warning +
                "\n\nこの内容で出力しますか？";
            if (!Confirm(message, "CSV 出力の最終確認")) return;
            Stage.Text = "元の CSV を再確認中";
            await _storage.CheckAsync(data.Path, token);
            var result = await _storage.WriteAsync(path, () =>
                CsvService.Export(data, plan, destination, destination.Exists, options, progress, token, _work.Key), token);
            Status.Text = $"出力完了　{result.Rows:N0} 行 / {plan.Length:N0} 列";
            string formulas = result.FormulaCells == 0 ? "" :
                $"\n\n数式として解釈される可能性があるセルが {result.FormulaCells:N0} 件あります。\n表計算ソフトには文字列として取り込んでください。";
            _dialogs.Notify($"{Status.Text}\n{destination.Path}" + formulas, "CSV を出力しました",
                result.FormulaCells == 0 ? MessageBoxImage.Information : MessageBoxImage.Warning);
        }, true);
    }

    internal HelpWindow? Guide { get; private set; }

    private void Help(object sender, RoutedEventArgs e)
    {
        if (Guide == null)
        {
            Guide = new HelpWindow { Owner = this };
            Guide.Closed += (_, _) => Guide = null;
            Guide.Show();
        }
        if (Guide.WindowState == WindowState.Minimized) Guide.WindowState = WindowState.Normal;
        Guide.Activate();
    }
}
