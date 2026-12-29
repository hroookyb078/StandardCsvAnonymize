using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using StandardCsvAnonymize.App;
using StandardCsvAnonymize.Core;
using StandardCsvAnonymize.Infrastructure;
using Microsoft.Win32;

internal static partial class Program
{
    private sealed class TestDialogs : IDialogs
    {
        public string Path { get; set; } = "";
        public string Name { get; set; } = "";
        public bool Accept { get; set; } = true;
        public string LastQuestion { get; private set; } = "";
        public List<string> Notifications { get; } = [];
        public string LastNotification => Notifications.LastOrDefault() ?? "";
        public bool CancelChooser { get; set; }
        public string? Choose(FileDialog dialog)
        {
            Check(!dialog.AddToRecent, "Do not add paths to Windows recent files");
            return CancelChooser ? null : Path;
        }
        public string? ChooseFolder(string title = "CSV のフォルダを開く") => CancelChooser ? null : Path;
        public FolderEntry? InExplorer { get; private set; }
        public string? InEditor { get; private set; }
        public void OpenEditor(string path) => InEditor = path;
        public string? Copied { get; private set; }
        public void ShowInExplorer(FolderEntry entry) => InExplorer = entry;
        public void CopyPath(string path) => Copied = path;
        public string? AskName(string title, string initial, string? message, bool group = false) => Name;
        public int GroupPrompts { get; private set; }
        public Func<string[]>? DisplayedHeaders { get; set; }
        public int Conflicts { get; private set; }
        public RuleChoice? Choice { get; set; } = 1;
        public GroupResolution? LastReview { get; private set; }
        public bool ApplyGroup(GroupResolution review)
        {
            Check(DisplayedHeaders!().SequenceEqual(review.Headers), "The current CSV is displayed before a dictionary prompt");
            LastReview = review;
            GroupPrompts++;
            return Accept;
        }
        public RuleChoice? Resolve(GroupConflict conflict)
        {
            Conflicts++;
            return Choice;
        }
        public bool Confirm(string message, string title)
        {
            LastQuestion = message;
            return Accept;
        }
        public void Notify(string message, string title, MessageBoxImage icon) => Notifications.Add(message);
    }

    [STAThread]
    private static int Main(string[] args)
    {
        var app = new App();
        app.InitializeComponent();
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        var folder = Directory.CreateTempSubdirectory("standardcsv-ui-").FullName;
        app.Startup += async (_, _) =>
        {
            try
            {
                if (args is ["--measure-preview" or "--measure-fields", "tall" or "wide"])
                    await MeasurePreview(folder, args[1] == "wide", args[0] == "--measure-fields");
                else
                    await Verify(folder, args.FirstOrDefault());
                Console.WriteLine("UI smoke passed.");
                app.Shutdown(0);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(ex);
                app.Shutdown(1);
            }
        };
        try { return app.Run(); }
        finally { Directory.Delete(folder, true); }
    }

    private static void Check(bool test, string description)
    {
        if (!test) throw new InvalidOperationException(description);
    }

    private static void Click(Button button)
    {
        Check(button.IsEnabled, "Button disabled: " + button.Content);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    private static void OpenFromMenu(MainWindow w, bool folder = false)
    {
        var menu = w.OpenAnother.ContextMenu!;
        Check(menu.Items.Count == 2 && w.OpenAnother.Content is System.Windows.Shapes.Path, "Single icon opens CSV or folder");
        if (menu.IsOpen) menu.IsOpen = false;
        var choice = (MenuItem)menu.Items[folder ? 1 : 0];
        Check(choice.InputGestureText == (folder ? "Ctrl+Shift+O" : "Ctrl+O"), "Open menu keyboard hint");
        choice.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
    }

    private static async Task Verify(string root, string? pictures)
    {
        var options = Preferences.Default with { LayoutFolder = Path.Combine(root, "layouts") };
        var profile = new SettingsProfile(root);
        profile.Save(options);
        var store = new LayoutStore(options.LayoutFolder);
        string[] headers = ["申込ID", "氏名", "生年月日", "部署", "電話番号", "郵便番号", "住所", "メールアドレス", "備考"];
        Rule[] rules = [new(Method.Keep, new()), new(Method.MaskCharacters, new("＊")),
            new(Method.FixedDate, new(Value: "2000/01/01")), new(Method.Keep, new()),
            new(Method.Partial, new("*", Prefix: 4, Suffix: 5)), new(Method.ReplaceDigits, new("0")),
            new(Method.FixedValue, new(Value: "東京都")), new(Method.Blank, new()), new(Method.Blank, new())];
        var template = Mapping.Create("顧客台帳・社内確認用", headers, headers.Select((h, i) =>
            new Assignment(h, rules[i], Origin.Manual)).ToArray());
        store.Save(template);
        var path = Path.Combine(root, "顧客台帳.csv");
        var data = "A-001,山田 太郎,1985/05/01,営業部,090-0000-1111,000-0000,東京都テスト区,a@example.test,テスト";
        File.WriteAllText(path, string.Join(',', headers) + ",追加項目\n" + data + ",新規\n" + data + ",\n");
        var dialogs = new TestDialogs { Path = path };
        var w = new MainWindow(root, dialogs)
        {
            ShowInTaskbar = false, ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -12000, Top = -12000, Width = 1240, Height = 820
        };
        var vm = (Workspace)w.DataContext;
        dialogs.DisplayedHeaders = () => w.Fields.Items.Cast<FieldView>().Select(f => f.Setting.Header).ToArray();
        w.Show();

        async Task Render(string? name = null, Window? window = null)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var main = window as MainWindow ?? w;
            await main.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Loaded);
            while (main.Busy.Visibility == Visibility.Visible) await Task.Delay(25, timeout.Token);
            await w.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            (window ?? w).UpdateLayout();
            while (main.PreviewPanel.Loading || main.SampleLoading)
            {
                await Task.Delay(5, timeout.Token);
                await w.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                (window ?? w).UpdateLayout();
            }
            if (pictures == null || name == null) return;
            Directory.CreateDirectory(pictures);
            var canvas = (FrameworkElement)(window ?? w).Content;
            var image = new RenderTargetBitmap((int)canvas.ActualWidth, (int)canvas.ActualHeight,
                96, 96, PixelFormats.Pbgra32);
            image.Render(canvas);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(image));
            using var file = File.Create(Path.Combine(pictures, name + ".png"));
            encoder.Save(file);
        }

        await VerifyManagement(root, Render);
        await VerifyBulkFeatures(root, Render);
        await VerifyLayoutEditing(root, Render);
        await VerifyFieldRecords(root, Render);
        await VerifyFullPreview(root, Render);
        await Render("welcome");
        Check(OptionsPage.Notices().Contains(".NET Foundation"), "Embedded licenses");
        Check(w.Welcome.IsVisible && w.OpenFirst.ActualHeight == w.OpenFirstFolder.ActualHeight, "Welcome has equally sized buttons");
        Check(w.DictionaryHint.IsVisible && w.DictionaryHint.Text.Contains("新規作成") && !w.Groups.IsEnabled &&
            w.ReloadGroups.IsEnabled && !w.DictionaryActions.IsVisible, "An empty library explains how to add a dictionary");
        Click(w.HelpButton);
        var help = w.Guide ?? throw new InvalidOperationException("No help window");
        help.Top = help.Left = -12000;
        help.ShowInTaskbar = false;
        await Render("guide", help);
        Check(help.IsVisible && help.Topics.Items.Count == 7, "Dedicated guide");
        var contents = string.Join(" ", HelpWindow.Pages.Select(p =>
            p.Name + p.Title + p.Lead + p.Description + p.Emphasis + string.Join(" ", p.Sections.Select(i => i.Title + i.Body))));
        Check(!new[] { "職員番号", "人事", "給与", "M候補", "M設定済" }.Any(contents.Contains) &&
            contents.Contains("社員番号") && contents.Contains("マスキング辞書") && !contents.Contains("マスキンググループ"), "Guide examples for businesses");
        help.Topics.SelectedIndex = 2;
        await Render("cautions", help);
        Check(help.Reader.DataContext is HelpWindow.Topic { Sections.Length: 6 } page &&
            page.Emphasis!.Contains("データ全体の匿名化") && page.Sections[^1].Body.Contains("外部委託先"), "Cautions");
        help.Topics.SelectedItem = "免責事項";
        await Render("disclaimer", help);
        Check(help.Reader.DataContext is HelpWindow.Topic disclaimer && disclaimer.Description.Contains("保証しません") &&
            disclaimer.Lead.Contains("必ず目視") && disclaimer.Sections.Any(i => i.Body.Contains("組み合わせ")), "Disclaimer and visual checks");
        Click(w.HelpButton);
        Check(ReferenceEquals(w.Guide, help), "Reuse help window");
        help.Close();
        Check(w.Guide == null, "Help closed");
        Click(w.OpenFirst);
        await Render("empty");
        CheckWorkspaceLayout(w);
        Check(w.Fields.Items.Count == 10 && !w.Run.IsEnabled, "New header");
        w.Layouts.SelectedIndex = 0;
        Click(w.ApplyLayout);
        await Render();
        w.Fields.SelectedIndex = 4;
        await Render("candidate");
        w.Width = 960;
        w.Height = 610;
        await Render("candidate-small");
        CheckWorkspaceLayout(w);
        Check(w.Search.ActualWidth >= 90, "Minimum size search with confirmation");
        w.Width = 1240;
        w.Height = 820;
        Check(vm.Candidates == 9 && vm.Pending == 10 && !w.Run.IsEnabled, "Template protection");
        Check(vm.Fields[1].Personal && vm.Fields[1].Masked && !vm.Fields[0].Masked, "Distinct field markers");
        Check(w.Fields.Columns.Take(4).Select(c => c.Header.ToString()).SequenceEqual(["No.", "候補", "設定済", "ヘッダー"]),
            "Dedicated marker columns");
        Check(!vm.Fields[1].MaskConfirmed && vm.Fields[1].CandidateMark == "●" && vm.Fields[2].CandidateMark == "●" && vm.Fields[2].OrangeMark,
            "Unapproved columns stay marked");
        w.OnlyPersonal.IsChecked = true;
        Check(w.Fields.Items.Count == 7, "Filter all personal columns");
        w.OnlyKept.IsChecked = true;
        Check(w.Fields.Items.Count == 1, "Filter kept personal columns");
        w.OnlyPersonal.IsChecked = false;
        Check(w.Fields.Items.Count == 2, "Filter keep");
        w.OnlyMasked.IsChecked = true;
        Check(w.Fields.Items.Count == 9, "Filter union");
        w.OnlyKept.IsChecked = false;
        Check(w.Fields.Items.Count == 7, "Filter masks");
        w.OnlyMasked.IsChecked = false;
        w.OnlyPending.IsChecked = true;
        w.Search.Text = "追加";
        Check(w.Fields.Items.Count == 1, "Search");
        w.Editor.Methods.SelectedValue = Method.FixedValue;
        Check(!w.Editor.Commit.IsEnabled, "Parameter validation");
        w.Editor.Fixed.Text = "ﾃｽﾄ ガパＡ";
        Check(w.Editor.KanaInfo.Text.Contains("混在"), "Kana width feedback");
        Click(w.Editor.NarrowKana);
        Check(w.Editor.Fixed.Text == "ﾃｽﾄ ｶﾞﾊﾟＡ", "Narrow only kana");
        w.Editor.Fixed.Text = "ﾃｽﾄ ｶﾞﾊﾟＡガ";
        Check(w.Editor.After.Text == w.Editor.Fixed.Text, "Fixed preview preserves kana");
        await Render("kana");
        Click(w.Editor.Commit);
        Check(w.Fields.Items.Count == 0 && vm.Pending == 9, "Apply rule");
        w.Search.Clear();
        w.OnlyPending.IsChecked = false;
        dialogs.Accept = false;
        Click(w.Approve);
        Check(vm.Candidates == 9 && dialogs.LastQuestion.Contains("保持"), "Keep warning");
        dialogs.Accept = true;
        Click(w.Approve);
        Check(vm.Candidates == 0 && w.Run.IsEnabled, "Approved");
        Check(vm.Fields[1].MaskConfirmed && vm.Fields[2].CandidateMark == "●", "Confirmed green dots");
        Check(w.Editor.Fixed.FontFamily.Source == w.FontFamily.Source, "Restore inherited font");
        dialogs.Name = "新しい台帳";
        Click(w.SaveNew);
        await Render();
        Check(store.Read().Layouts.Length == 2 && !vm.Dirty && w.Update.IsEnabled, "Saved template as new");
        var output = Path.Combine(root, "output.csv");
        dialogs.Path = output;
        Click(w.Run);
        await Render();
        Check(dialogs.LastNotification.Contains("出力完了"), "Export notification");
        var written = CsvService.Inspect(output);
        Check(written.Rows == 2 && written.Sample[0][4] == "090-****-1111" && written.Sample[0][9] == "ﾃｽﾄ ｶﾞﾊﾟＡガ", "CSV output");
        dialogs.Accept = false;
        Click(w.Run);
        await Render();
        Check(dialogs.LastQuestion.Contains("上書き") && written.Digest == CsvService.Inspect(output).Digest, "Decline overwrite");
        dialogs.Accept = true;
        w.Fields.SelectAll();
        w.Editor.Methods.SelectedValue = Method.Blank;
        Click(w.Editor.Commit);
        Check(w.Run.IsEnabled && vm.Ready, "Bulk edit");
        Click(w.Update);
        await Render();
        Check(store.Read().Layouts.Single(l => l.Id != template.Id).Columns.All(c => c.Method == Method.Blank), "Updated");
        Check(store.Read().Layouts.Single(l => l.Id == template.Id).Columns.SequenceEqual(template.Columns), "Unchanged template");
        Click(w.Editor.ClearButton);
        Check(!w.Run.IsEnabled && vm.Pending == 1, "Unset");
        File.WriteAllText(path, string.Join(',', headers) + "\n" + data);
        dialogs.Path = path;
        OpenFromMenu(w);
        await Render("restored");
        Check(w.Run.IsEnabled && vm.Ready && vm.Active?.Id == template.Id, "Restored exact layout");
        w.MaskedTab.IsChecked = true;
        await Render("preview");
        Check(w.PreviewPanel.Position.Total == 1 && w.PreviewPanel.Table.Displayed(1, 4) == "090-****-1111", "Preview");
        w.FieldsTab.IsChecked = true;
        w.Fields.SelectedIndex = 4;
        w.Width = 960;
        w.Height = 610;
        await Render("small");
        w.LibraryTab.IsChecked = true;
        await Render("library");
        Check(w.LibraryPanel.Columns.Items.Count == 9, "Layout details");
        var library = w.LibraryPanel;
        var layoutGrid = MainWindow.Descendant<ScrollViewer>(library.Columns)!;
        Check(layoutGrid.ScrollableWidth < 1, $"Narrow layout grid, extent {layoutGrid.ExtentWidth}, viewport {layoutGrid.ViewportWidth}, columns " +
            string.Join(", ", library.Columns.Columns.Select(c => c.ActualWidth)));
        dialogs.Path = Path.Combine(root, "layout.json");
        Click(library.ExportButton);
        await Render();
        Check(LayoutStore.Import(dialogs.Path).Id == template.Id, "Exported selected layout");
        dialogs.Name = "共有設定";
        Click(library.ImportButton);
        await Render();
        Check(library.List.Items.Count == 3, "Imported");
        dialogs.Name = "複製";
        Click(library.CopyButton);
        await Render();
        Check(library.List.Items.Count == 4, "Duplicated");
        dialogs.Name = "名前変更後";
        Click(library.RenameButton);
        await Render();
        Check(library.NameLabel.Text == dialogs.Name, "Renamed");
        Click(library.DeleteButton);
        await Render();
        Check(library.List.Items.Count == 3, "Deleted");
        w.WorkTab.IsChecked = true;
        dialogs.Path = path;
        OpenFromMenu(w);
        await Render();
        Check(vm.Active == null && vm.Pending == 9 && w.Layouts.SelectedIndex == -1, "Multiple exact layouts require choice");
        w.Layouts.SelectedValue = template.Id;
        Click(w.ApplyLayout);
        await Render();
        Check(vm.Active?.Id == template.Id && w.Run.IsEnabled, "Select exact layout");
        var otherInstance = new LayoutStore(options.LayoutFolder);
        otherInstance.Delete(template);
        OpenFromMenu(w);
        await Render();
        Check(vm.Active?.Name == "共有設定", "Refresh changed layouts on open");
        Click(w.Unapply);
        Check(vm.Active == null && vm.Pending == 9 && !w.Update.IsEnabled && !w.Run.IsEnabled, "Clear automatic rules");
        Check(store.Read().Layouts.Length == 2 && w.Layouts.SelectedIndex == -1, "Detach is non-destructive");
        w.Fields.SelectedIndex = 3;
        await Render();
        var menu = w.OpenMethods() ?? throw new InvalidOperationException("No method menu");
        ((MenuItem)menu.Items[(int)Method.Blank]).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        await Render();
        Check(vm.Fields[3].Masked && w.Fields.CurrentColumn == w.MethodColumn && w.Fields.SelectedIndex == 3,
            "Inline edit retains method cell and row");
        Check(!w.Run.IsTabStop, "No accidental tab to export");
        menu = w.OpenMethods()!;
        ((MenuItem)menu.Items[(int)Method.FixedValue]).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Check(w.Editor.HasDraft && !w.Editor.Commit.IsEnabled, "Inline parameter method requires value");
        w.Editor.Fixed.Text = "ｶﾅ";
        w.Editor.Fixed.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(w),
            Environment.TickCount, Key.Enter) { RoutedEvent = Keyboard.KeyDownEvent });
        Check(vm.Fields[3].After == "ｶﾅ" && w.Fields.CurrentColumn == w.MethodColumn, "Method cell after commit");
        dialogs.Accept = false;
        Click(w.Unapply);
        Check(vm.Pending == 8, "Decline discard");
        dialogs.Accept = true;
        w.SettingsTab.IsChecked = true;
        var optionsPage = w.OptionsPanel;
        optionsPage.AutoApply.IsChecked = false;
        optionsPage.PersonalTab.IsSelected = true;
        await Render("names-small");
        optionsPage.NameInput.Text = "特記事項";
        Check(optionsPage.PersonalTab.Cursor != Cursors.Hand && ((FrameworkElement)optionsPage.PersonalTab.Content).Cursor != Cursors.Hand &&
            optionsPage.AddName.Cursor == Cursors.Hand && optionsPage.NameInput.Cursor != Cursors.Hand, "Only interactive controls use hand cursor");
        Check(optionsPage.Names.Items.Count == 67, "All 67 supplied terms");
        optionsPage.Category.SelectedValue = PersonalCategory.Sensitive;
        optionsPage.Match.SelectedValue = MatchMode.Exact;
        Click(optionsPage.AddName);
        Check(optionsPage.Names.SelectedIndex == 67, "New term selected");
        optionsPage.NameInput.Text = "事業所";
        Click(optionsPage.EditName);
        Check(optionsPage.Names.SelectedItem is OptionsPage.TermView { Item.Name: "事業所", Item.Match: MatchMode.Exact },
            "Edit personal header");
        Click(optionsPage.MoveUp);
        Check(optionsPage.Names.SelectedIndex == 66, "Move up");
        Click(optionsPage.MoveDown);
        Check(optionsPage.Names.SelectedIndex == 67, "Move down");
        optionsPage.SortBy(optionsPage.Names.Columns[1]);
        Check(optionsPage.Names.Items.Cast<OptionsPage.TermView>().Select(x => x.Name)
            .SequenceEqual(optionsPage.Names.Items.Cast<OptionsPage.TermView>().Select(x => x.Name).Order()), "Sort asc");
        optionsPage.SortBy(optionsPage.Names.Columns[1]);
        Check(optionsPage.Names.Items.Cast<OptionsPage.TermView>().Select(x => x.Name)
            .SequenceEqual(optionsPage.Names.Items.Cast<OptionsPage.TermView>().Select(x => x.Name).OrderDescending()), "Sort desc");
        var dictionaryPath = Path.Combine(root, "custom.json");
        dialogs.Path = dictionaryPath;
        Click(optionsPage.ExportNames);
        await Render();
        var exported = PersonalDictionary.Import(dictionaryPath);
        Check(exported.Length == 68 && exported.Any(x => x.Name == "事業所"), "Export items");
        Click(optionsPage.RemoveName);
        Check(optionsPage.Names.Items.Count == 67, "Remove personal header");
        dialogs.Accept = false;
        Click(optionsPage.ImportNames);
        await Render();
        Check(optionsPage.Names.Items.Count == 67, "Cancel import");
        dialogs.Accept = true;
        Click(optionsPage.ImportNames);
        await Render();
        Check(optionsPage.Names.Items.Count == 68 && profile.Read().PersonalItems!.Length == 67, "Import still needs save");
        Click(optionsPage.SaveOptions);
        await Render();
        Check(vm.Fields[3].Personal && !profile.Read().AutoApply && profile.Read().PersonalItems!.SequenceEqual(exported),
            "Save ordered items and auto apply");
        w.Width = 1240;
        w.Height = 820;
        optionsPage.Names.SelectedIndex = 2;
        optionsPage.Names.ScrollIntoView(optionsPage.Names.SelectedItem);
        await Render("names");
        optionsPage.LayoutTab.IsSelected = true;
        await Render("distribution");
        var portable = Path.Combine(root, "distribution");
        w.DistributeSettings(profile.Read(), portable);
        await Render();
        var distributed = new SettingsProfile(root, portable);
        Check(distributed.Portable && distributed.Read().PersonalItems!.SequenceEqual(exported) &&
            distributed.Read().LayoutFolder == Path.Combine(portable, "Layouts"), "Distribute profile");
        w.Width = 960;
        w.Height = 610;
        dialogs.Path = path;
        w.WorkTab.IsChecked = true;
        OpenFromMenu(w);
        await Render();
        Check(vm.Active == null && vm.Pending == 9 && w.ApplyLayout.IsEnabled, "No automatic application");
        Click(w.ApplyLayout);
        await Render();
        Check(vm.Active != null && vm.Ready, "Manual application");
        w.InputCode.SelectedValue = CsvEncoding.Cp932;
        w.OutputCode.SelectedValue = CsvEncoding.Cp932;
        await Render("encoding");
        Check(w.InputCode.Text == "CP932 (Shift_JIS)" && w.OutputCode.Text == w.InputCode.Text, "Encoding label");
        File.WriteAllText(path, string.Join(',', headers) + "\n" + string.Join("\n", Enumerable.Repeat(data, 50)));
        OpenFromMenu(w);
        await Render();
        Click(w.ApplyLayout);
        await Render();
        w.CompareTab.IsChecked = true;
        await Render("comparison");
        var view = w.PreviewPanel;
        Check(view.Table.Displayed(1, 4) == "090-0000-1111" && view.Bottom.Displayed(1, 4) == "090-****-1111",
            "Comparison content");
        view.Horizontal.Value = 170;
        view.Vertical.Value = 12;
        await Render("scrolled");
        Check(view.Position.First == 13 && view.Position.Left == 170 && view.Table.Displayed(13, -1) == "13" &&
            view.Bottom.Displayed(13, -1) == "13", "Both panes scroll forward");
        view.Horizontal.Value = view.Vertical.Value = 0;
        await Render();
        Check(view.Table.Displayed(1, 0) == view.Bottom.Displayed(1, 0) && view.Position.Left == 0 &&
            view.Position.First == 1, "Both panes scroll back");
        view.Horizontal.Value = view.Horizontal.Maximum;
        view.Vertical.Value = view.Vertical.Maximum;
        await Render();
        Check(view.Position.Last == 50 && view.Position.EndColumn == 8 &&
            view.Table.Displayed(50, 8) != null && view.Bottom.Displayed(50, 8) != null,
            "Last row and column remain aligned");
        w.FieldsTab.IsChecked = true;
        string wide = string.Join(",", Enumerable.Range(1, Layout.MaxColumns));
        File.WriteAllText(path, wide + "\n" + wide);
        OpenFromMenu(w);
        await Render();
        w.OriginalTab.IsChecked = true;
        await Render();
        Check(view.Position.Columns == 2048 && view.Table.Children.Count < 100, "Bounded column creation");
        view.Shortcut(Key.End);
        await Render("wide");
        Check(view.Table.Displayed(1, 2047) == "2048", "Final column accessible");
        w.FieldsTab.IsChecked = true;
        w.Fields.SelectAll();
        w.Editor.Methods.SelectedValue = Method.Blank;
        Click(w.Editor.Commit);
        Check(vm.Ready && vm.Fields.Length == Layout.MaxColumns, "Bulk assignment on wide CSV");
        w.MaskedTab.IsChecked = true;
        await Render();
        Check(view.Position.EndColumn == 2047 && view.Table.Displayed(1, 2047) == "（空欄）",
            "Masked view preserves selected range");
        w.FieldsTab.IsChecked = true;
        w.Fields.UnselectAll();
        w.Fields.SelectedItem = vm.Fields[0];
        w.Fields.SelectedItems.Add(vm.Fields[^1]);
        w.Editor.Methods.SelectedValue = Method.Keep;
        Click(w.Editor.Commit);
        w.CompareTab.IsChecked = true;
        view.FilterBar.OnlyKept.IsChecked = true;
        await Render("wide-filtered");
        Check(view.Position.Columns == 2 && view.Table.Displayed(1, 0) == "1" &&
            view.Bottom.Displayed(1, 1) == "2048", "Project the two farthest columns in a wide CSV");
        dialogs.Path = Path.Combine(root, "wide-filtered-out.csv");
        Click(w.Run);
        await Render();
        var exportedWide = CsvService.Inspect(dialogs.Path);
        Check(exportedWide.Headers.SequenceEqual(vm.Data!.Headers) && exportedWide.Sample[0].Length == Layout.MaxColumns &&
            exportedWide.Sample[0][0] == "1" && exportedWide.Sample[0][^1] == "2048" &&
            exportedWide.Sample[0][1..^1].All(string.IsNullOrEmpty), "CSV output still processes every hidden column");
        w.WorkTab.IsChecked = true;
        w.Width = 1240;
        w.Height = 820;
        var demo = Path.Combine(root, "demo.csv");
        File.WriteAllText(demo, "職員番号,生年月日,住所,給料月額,電話,所属,事業所\n001,2024-02-29,三重県四日市市諏訪町,\"356,780円\",090-1234-5678,営業部,本所");
        dialogs.Path = demo;
        OpenFromMenu(w);
        await Render("advanced");
        Check(vm.Fields[6].CandidateMark == "▲" && vm.Fields[1].CandidateMark == "●" && vm.Fields[1].OrangeMark, "Sensitive and indirect");
        w.Fields.SelectedIndex = 1;
        w.Editor.Methods.SelectedValue = Method.RoundDate;
        w.Editor.DatePrecision.SelectedValue = DateUnit.Month;
        Check(w.Editor.After.Text == "2024-02-01", "Round date preview");
        Click(w.Editor.Commit);
        w.Fields.SelectedIndex = 2;
        w.Editor.Methods.SelectedValue = Method.TrimAddress;
        w.Editor.AddressPrecision.SelectedValue = AddressLevel.Municipality;
        Check(w.Editor.After.Text == "三重県四日市市", "Municipality preview");
        Click(w.Editor.Commit);
        w.Fields.SelectedIndex = 3;
        w.Editor.Methods.SelectedValue = Method.RoundNumber;
        w.Editor.Digits.Text = "2";
        Check(w.Editor.After.Text == "350,000円", "Round money preview");
        await Render("numbers");
        Click(w.Editor.Commit);
        w.Fields.SelectedIndex = 4;
        w.Editor.Methods.SelectedValue = Method.RegexReplace;
        w.Editor.Pattern.Text = "[";
        Check(!w.Editor.Commit.IsEnabled, "Invalid regex");
        w.Editor.Pattern.Text = @"\d{4}$";
        w.Editor.Replacement.Text = "****";
        Check(w.Editor.After.Text == "090-1234-****", "Replace preview");
        Click(w.Editor.Commit);
        w.Fields.SelectedIndex = 5;
        w.Editor.Methods.SelectedValue = Method.Keep;
        Click(w.Editor.Commit);
        w.Fields.SelectedIndex = 6;
        w.Editor.Methods.SelectedValue = Method.Blank;
        Click(w.Editor.Commit);
        w.Fields.SelectedIndex = 0;
        w.Editor.Methods.SelectedValue = Method.HmacSha256;
        var originalKey = w.Editor.Secret.Text;
        var hash = w.Editor.After.Text;
        Check(SessionKey.IsValid(originalKey) && hash.Length == 64 && !w.Editor.Secret.IsUndoEnabled, "Session key");
        w.Editor.Secret.Text = "abc";
        Check(!w.Editor.Commit.IsEnabled, "Require exactly 256 bits");
        w.Editor.Secret.Text = new string('0', 64);
        dialogs.Accept = false;
        Click(w.Editor.Commit);
        Check(vm.Key.Reveal() == originalKey && vm.Pending == 1, "Cancel restore");
        dialogs.Accept = true;
        Click(w.Editor.Commit);
        Check(vm.Key.Reveal() != originalKey && vm.Fields[0].After != hash, "Restore key after confirmation");
        w.Editor.Secret.Text = originalKey;
        Click(w.Editor.Commit);
        Check(vm.Ready && vm.Fields[0].After == hash, "Restored original output");
        w.Fields.SelectedIndex = 3;
        Check(w.Editor.Secret.Text == "", "Clear key when leaving method");
        await Render("configured");
        dialogs.Name = "人事";
        Click(w.SaveNew);
        await Render();
        Check(store.Read().Layouts.Any(l => l.Name == "人事"), "HMAC layout saved");
        dialogs.Path = Path.Combine(root, "advanced-out.csv");
        Click(w.Run);
        await Render();
        var sample = CsvService.Inspect(dialogs.Path).Sample[0];
        Check(sample.SequenceEqual([hash, "2024-02-01", "三重県四日市市", "350,000円", "090-1234-****", "営業部", ""]),
            "Advanced CSV export");
        Check(!Directory.EnumerateFiles(root, "*.json", SearchOption.AllDirectories)
            .Any(f => File.ReadAllText(f).Contains(originalKey)), "Key not serialized");
        dialogs.Path = Path.Combine(root, "second.csv");
        File.WriteAllText(dialogs.Path, "社員番号\n001");
        OpenFromMenu(w);
        await Render();
        w.Editor.Methods.SelectedValue = Method.HmacSha256;
        Check(w.Editor.Secret.Text == originalKey && w.Editor.After.Text == hash, "Reuse key across files");
        Click(w.Editor.Commit);
        dialogs.Name = "社員番号のハッシュ";
        Click(w.SaveNew);
        await Render();
        w.SettingsTab.IsChecked = true;
        await VerifyWorkspaceFeatures(w, vm, dialogs, root, options.LayoutFolder, Render);
        w.SettingsTab.IsChecked = true;
        optionsPage.Groups.SelectedIndex = 0;
        await Render("options");
        optionsPage.Ending.SelectedIndex = (optionsPage.Ending.SelectedIndex + 1) % optionsPage.Ending.Items.Count;
        dialogs.Accept = false;
        w.Close();
        Check(w.IsVisible && dialogs.LastQuestion.Contains("アプリ設定"), "Warn about unsaved options");
        dialogs.Accept = true;
        w.Close();
        Check(w.Editor.Secret.Text == "", "Key cleared at close");
        try { vm.Key.Reveal(); throw new InvalidOperationException("Expected disposed key"); }
        catch (ObjectDisposedException) { }
        await VerifyRecoveryAndReasons(root, Render);
        await VerifyHmacOutput(root, Render);
        await VerifyDictionaryEditing(root, Render);
    }
}
