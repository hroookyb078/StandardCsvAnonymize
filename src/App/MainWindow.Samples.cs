using System.Globalization;
using System.Windows;
using System.Windows.Input;

namespace StandardCsvAnonymize.App;

public partial class MainWindow
{
    private CancellationTokenSource? _sampleRead;
    private long _requestedSample;
    private string? _sampleWarning;
    internal bool SampleLoading => _sampleRead != null;

    // Count repeated clicks from the latest requested row, but leave the displayed
    // number and both examples together until the new record has actually arrived.
    private long SampleTarget => SampleLoading ? _requestedSample : _work.SampleNumber;

    private void RefreshSampleButtons()
    {
        FirstSample.IsEnabled = PreviousSample.IsEnabled = SampleTarget > 1;
        LastSample.IsEnabled = NextSample.IsEnabled = SampleTarget < _work.SampleCount;
        SampleInput.IsEnabled = _work.SampleCount > 1;
    }

    private void ResetSampleNavigation()
    {
        CancelSampleRead();
        SampleInput.Width = Math.Max(56, 12 + _work.SampleCount.ToString(CultureInfo.InvariantCulture).Length * 9);
        RestoreSampleNumber();
    }

    private void RestoreSampleNumber()
    {
        SampleInput.Text = _work.SampleNumber.ToString(CultureInfo.InvariantCulture);
        if (SampleInput.IsKeyboardFocused) SampleInput.SelectAll();
        if (_sampleWarning != null && Status.Text == _sampleWarning) Status.Text = "";
        _sampleWarning = null;
    }

    private void LeaveSampleInput(object sender, KeyboardFocusChangedEventArgs e) => RestoreSampleNumber();

    private async void SampleKey(object sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Enter or Key.Escape)) return;
        e.Handled = true;
        if (e.Key == Key.Escape)
        {
            CancelSampleRead();
            RestoreSampleNumber();
            return;
        }
        if (!long.TryParse(SampleInput.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out long number)
            || number < 1 || number > _work.SampleCount)
        {
            Status.Text = _sampleWarning = $"1～{_work.SampleCount:N0} のレコード番号を入力してください。";
            SampleInput.SelectAll();
            return;
        }
        await MoveToSample(number);
    }

    private async void ChangeSample(object sender, RoutedEventArgs e)
    {
        if (sender == FirstSample || sender == LastSample)
            await MoveToSample(sender == FirstSample ? 1 : _work.SampleCount);
        else
            await StepSample(sender == NextSample ? 1 : -1);
    }

    private Task StepSample(int delta) => MoveToSample(SampleTarget + delta);

    private void CancelSampleRead()
    {
        if (_sampleRead is not { } pending) return;
        _sampleRead = null;
        pending.Cancel();
        SampleProgress.Visibility = Visibility.Collapsed;
        RefreshSampleButtons();
    }

    private async Task MoveToSample(long number)
    {
        if (_operation != null || _work.Data is not { } data || _work.Reader is not { } reader ||
            number < 1 || number > data.Rows) return;
        CancelSampleRead();
        RestoreSampleNumber();
        if (number == _work.SampleNumber) return;

        using var request = new CancellationTokenSource();
        _requestedSample = number;
        _sampleRead = request;
        RefreshSampleButtons();
        try
        {
            var read = _storage.ReadAsync(data.Path, token =>
                reader.Read(number, 1, static (_, values) => values, token)[0], request.Token);
            if (await Task.WhenAny(read, Task.Delay(150, request.Token)) != read && _sampleRead == request)
                SampleProgress.Visibility = Visibility.Visible;
            var values = await read;
            if (_sampleRead != request || _work.Reader != reader) return;
            _work.ShowSample(number, values);
            Editor.RefreshSample(number);
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (_sampleRead == request && _work.Reader == reader)
                Warn(Explain(ex) + "\n表示レコードは変更していません。");
        }
        finally
        {
            if (_sampleRead == request)
            {
                _sampleRead = null;
                SampleProgress.Visibility = Visibility.Collapsed;
                RestoreSampleNumber();
                RefreshSampleButtons();
            }
        }
    }
}
