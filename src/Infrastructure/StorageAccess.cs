namespace StandardCsvAnonymize.Infrastructure;

public enum StorageState { Local, Remote, Disconnected, Denied, Unavailable, Unresponsive }

public sealed class StorageException(string path, StorageState state) : Exception(state switch
{
    StorageState.Disconnected => "ネットワークドライブまたは共有フォルダーに接続できません。接続と共有先を確認してください。",
    StorageState.Denied => "接続先へのアクセスが拒否されました。アクセス権と認証状態を確認してください。",
    StorageState.Unresponsive => "Windows から応答がなく、接続状態を確認できませんでした。接続先を確認して再試行してください。",
    _ => "保存場所を利用できません。フォルダーと接続先を確認してください。"
})
{
    public StorageState State { get; } = state;
    public bool IsFor(string target) => string.Equals(path, target, StringComparison.OrdinalIgnoreCase);
}

// Network calls, including queries to the redirector itself, may block. Never run them on
// the dispatcher or use elapsed CSV processing time to infer a network disconnection.
public sealed class StorageAccess
{
    private readonly Func<string, StorageState> _inspect;
    private readonly TimeSpan _checkLimit;
    private readonly TimeSpan _recheck;
    private readonly Dictionary<string, Task<StorageState>> _checking = new(StringComparer.OrdinalIgnoreCase);

    public StorageAccess() : this(WindowsConnections.Inspect) { }

    internal StorageAccess(Func<string, StorageState> inspect, TimeSpan? checkLimit = null, TimeSpan? recheck = null)
    {
        _inspect = inspect;
        _checkLimit = checkLimit ?? TimeSpan.FromSeconds(5);
        _recheck = recheck ?? TimeSpan.FromSeconds(2);
    }

    internal static StorageState? NetworkFailure(int code) => code switch
    {
        5 or 65 or 86 or 1219 or 1326 => StorageState.Denied,
        121 or 1460 => StorageState.Unresponsive,
        51 or 53 or 54 or 55 or 58 or 59 or 64 or 66 or 67 or 1167 or 1201 or 1203 or 1222 or 1225 or
            1231 or 1232 or 1233 or 1234 or 1236 or 2250 => StorageState.Disconnected,
        _ => null
    };

    internal static bool IsNetworkError(Exception error) =>
        error is DriveNotFoundException || error is IOException && NetworkFailure(error.HResult & 0xffff) != null;

    private static StorageState FailureState(Exception error) =>
        NetworkFailure(error.HResult & 0xffff) ?? StorageState.Disconnected;

    // Share a pending native call across retries. Do not cache a successful or failed check.
    private Task<StorageState> Inspect(string path)
    {
        lock (_checking)
        {
            if (_checking.TryGetValue(path, out var pending)) return pending;
            return _checking[path] = Task.Run(() =>
            {
                try { return _inspect(path); }
                catch (Exception e) when (IsNetworkError(e)) { return FailureState(e); }
                catch (UnauthorizedAccessException) { return StorageState.Denied; }
                catch (Exception) { return StorageState.Unavailable; }
                finally { lock (_checking) _checking.Remove(path); }
            });
        }
    }

    public async Task<StorageState> CheckAsync(string path, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        StorageState state;
        try { state = await Inspect(path).WaitAsync(_checkLimit, token).ConfigureAwait(false); }
        catch (TimeoutException) { throw new StorageException(path, StorageState.Unresponsive); }
        return state is StorageState.Local or StorageState.Remote ? state : throw new StorageException(path, state);
    }

    public Task<T> ReadAsync<T>(string path, Func<T> read, CancellationToken token = default) =>
        ReadAsync(path, _ => read(), token);

    public Task ReadAsync(string path, Action read, CancellationToken token = default) =>
        ReadAsync(path, () => { read(); return true; }, token);

    public async Task<T> ReadAsync<T>(string path, Func<CancellationToken, T> read, CancellationToken token = default)
    {
        var state = await CheckAsync(path, token).ConfigureAwait(false);
        using var source = CancellationTokenSource.CreateLinkedTokenSource(token);
        var cancellation = source.Token;
        var work = Task.Run(() => read(cancellation), cancellation);
        try
        {
            if (state == StorageState.Remote)
            {
                using var timer = new PeriodicTimer(_recheck);
                while (!work.IsCompleted)
                {
                    var tick = timer.WaitForNextTickAsync(cancellation).AsTask();
                    if (await Task.WhenAny(work, tick).ConfigureAwait(false) == work) break;
                    await tick.ConfigureAwait(false);
                    await CheckAsync(path, cancellation).ConfigureAwait(false);
                }
            }
            return await work.WaitAsync(cancellation).ConfigureAwait(false);
        }
        catch (Exception e) when (IsNetworkError(e)) { throw new StorageException(path, FailureState(e)); }
        catch (UnauthorizedAccessException) when (state == StorageState.Remote) { throw new StorageException(path, StorageState.Denied); }
        finally
        {
            // Only reads can be abandoned. A late result must never change the UI or files.
            source.Cancel();
            _ = work.ContinueWith(t => _ = t.Exception, CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }
    }

    public Task WriteAsync(string path, Action write, CancellationToken token = default) =>
        WriteAsync(path, () => { write(); return true; }, token);

    public async Task<T> WriteAsync<T>(string path, Func<T> write, CancellationToken token = default)
    {
        var state = await CheckAsync(path, token).ConfigureAwait(false);
        // Once started, wait for the writer's own cancellation/atomic commit. Never retry or
        // redirect an in-flight write to a different destination.
        try { return await Task.Run(write, token).ConfigureAwait(false); }
        catch (Exception e) when (IsNetworkError(e)) { throw new StorageException(path, FailureState(e)); }
        catch (UnauthorizedAccessException) when (state == StorageState.Remote) { throw new StorageException(path, StorageState.Denied); }
    }
}
