using System.Windows;
using System.Windows.Controls;
using StandardCsvAnonymize.Core;

namespace StandardCsvAnonymize.App;

// Status flags form a union. Candidate, method and header are additional constraints.
internal readonly record struct ColumnFilter(bool Pending, bool Personal, bool Masked, bool Kept, Method? Processing = null)
{
    internal bool Matches(FieldView field) => (!Personal || field.Personal) &&
        Matches(field.Setting.Rule.Method, field.Pending);

    internal bool Matches(Method method, bool pending) =>
        (Processing == null || Processing == method) &&
        ((!Pending && !Masked && !Kept) || (Pending && pending) ||
            (Masked && method is not (Method.Unset or Method.Keep)) || (Kept && method == Method.Keep));
}

public partial class ColumnFilters : UserControl
{
    private bool _updating;
    private TextBox? _search;
    private PersonalNames? _names;
    private readonly Dictionary<string, bool> _candidates = new(StringComparer.Ordinal);
    internal event Action? Changed;
    internal ColumnFilter Value { get; private set; }

    public ColumnFilters()
    {
        InitializeComponent();
        foreach (var box in new[] { OnlyPending, OnlyPersonal, OnlyMasked, OnlyKept })
        {
            box.Checked += Change;
            box.Unchecked += Change;
        }
        MethodFilter.SelectionChanged += Change;
        ClearFilters.IsEnabled = false;
    }

    internal void ConfigureManagement(TextBox search, DataGrid table, bool dictionary)
    {
        _updating = true;
        _search = search;
        _search.TextChanged += Change;
        SelectVisible.Click += (_, _) =>
        {
            if (table.SelectedItems.Count == table.Items.Count) table.UnselectAll();
            else table.SelectAll();
            table.Focus();
        };
        if (dictionary) OnlyPending.Visibility = Visibility.Collapsed;
        MethodFilter.Visibility = SelectVisible.Visibility = Visibility.Visible;
        MethodFilter.ItemsSource = Enum.GetValues<Method>().Where(m => !dictionary || m != Method.Unset)
            .Select(m => new Choice<Method?>(m, m.Caption())).Prepend(new(null, "すべての処理方法")).ToArray();
        MethodFilter.SelectedIndex = 0;
        _updating = false;
    }

    internal void ConfigureNames(PersonalNames names)
    {
        _names = names;
        _candidates.Clear();
        if (Value.Personal) Changed?.Invoke();
    }

    internal void ClearCandidates() => _candidates.Clear();

    internal bool Matches(string header, Method method, bool approval = false)
    {
        if (!Value.Matches(method, method == Method.Unset || approval) ||
            !header.Contains(_search!.Text, StringComparison.OrdinalIgnoreCase)) return false;
        if (!Value.Personal) return true;
        if (!_candidates.TryGetValue(header, out bool candidate))
            _candidates[header] = candidate = _names!.Matches(header);
        return candidate;
    }

    internal void ShowCount(TextBlock count, int shown, int total, int selected)
    {
        count.Text = selected > 0 ? $"選択 {selected:N0} / {shown:N0}" : shown < total ? $"{shown:N0} / {total:N0} 件" : "";
        count.ToolTip = $"全 {total:N0} 件中 {shown:N0} 件を表示、{selected:N0} 件を選択";
        SelectVisible.IsEnabled = shown > 0;
        bool all = shown > 0 && shown == selected;
        SelectVisible.Content = all ? "選択解除" : "全選択";
        SelectVisible.ToolTip = all ? "すべての選択を解除" : "表示中の全項目を選択（一覧で Ctrl+A）";
    }

    internal void Reset(bool notify = true)
    {
        _updating = true;
        OnlyPending.IsChecked = OnlyPersonal.IsChecked = OnlyMasked.IsChecked = OnlyKept.IsChecked = false;
        _search?.Clear();
        if (_search != null) MethodFilter.SelectedIndex = 0;
        _updating = false;
        Value = default;
        ClearFilters.IsEnabled = false;
        if (notify) Changed?.Invoke();
    }

    private void Clear(object sender, RoutedEventArgs e) => Reset();

    private void Change(object sender, RoutedEventArgs e)
    {
        if (_updating) return;
        Value = new(OnlyPending.IsChecked == true, OnlyPersonal.IsChecked == true, OnlyMasked.IsChecked == true,
            OnlyKept.IsChecked == true, MethodFilter.SelectedValue as Method?);
        ClearFilters.IsEnabled = Value != default || _search?.Text.Length > 0;
        Changed?.Invoke();
    }
}
