using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;

namespace StandardCsvAnonymize.App;

public partial class MainWindow
{
    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        ((HwndSource)PresentationSource.FromVisual(this)).AddHook(HorizontalWheel);
    }

    private IntPtr HorizontalWheel(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int MouseHWheel = 0x020E;
        if (message == MouseHWheel && PreviewPanel.IsVisible && Shell.IsEnabled && _operation == null)
            handled = PreviewPanel.ScrollAcross((short)(wParam.ToInt64() >> 16));
        return IntPtr.Zero;
    }

    private void ShowPreview()
    {
        var mode = FieldsTab.IsChecked == true ? PreviewMode.Fields :
            CompareTab.IsChecked == true ? PreviewMode.Compare :
            MaskedTab.IsChecked == true ? PreviewMode.Masked : PreviewMode.Original;
        FieldsPanel.Visibility = Show(mode == PreviewMode.Fields);
        PreviewPanel.Visibility = Show(mode != PreviewMode.Fields);
        PreviewPanel.ShowDocument(_work.Data, _work.Fields, mode, _storage, Editor.HasDraft);
    }

    internal static T? Descendant<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T found) return found;
            if (Descendant<T>(child) is { } nested) return nested;
        }
        return null;
    }
}
