using StandardCsvAnonymize.Infrastructure;

namespace StandardCsvAnonymize.Tests;

// Do not starve simulated blocking calls of thread-pool workers while the
// million-row and wide-file tests run. Keep all probe deadlines unchanged.
[CollectionDefinition(nameof(StorageAccessTests), DisableParallelization = true)]
public sealed class StorageTimingCollection { }

[Collection(nameof(StorageAccessTests))]
public sealed class StorageAccessTests : FileTests
{
    // All server, share and drive names are passed only to fake Windows providers.
    private const string Share = @"\\files.invalid\test";
    private const string Sample = Share + @"\data\source.csv";

    [Theory]
    [InlineData(Sample, Share)]
    [InlineData(@"\\?\UNC\files.invalid\test\data", Share)]
    [InlineData(@"Z:\data\source.csv", "Z:")]
    [InlineData(@"\\?\Z:\data", "Z:")]
    public void RecognizesUncAndMappedDrivesWithoutReadingDisconnectedTargets(string path, string expected)
    {
        if (!OperatingSystem.IsWindows()) return;
        int sessions = 0;
        var state = WindowsConnections.Inspect(path, root =>
        {
            Assert.Equal(@"Z:\", root);
            return StorageState.Remote;
        }, connection =>
        {
            sessions++;
            Assert.Equal(expected, connection);
            return StorageState.Disconnected;
        }, _ => throw new InvalidOperationException("Unexpected file I/O"));
        Assert.Equal(StorageState.Disconnected, state);
        Assert.Equal(1, sessions);
    }

    [Theory]
    [InlineData(StorageState.Local)]
    [InlineData(StorageState.Unavailable)]
    [InlineData(StorageState.Disconnected)]
    public void LocalOrMissingDrivesDoNotStartSessions(StorageState drive)
    {
        if (!OperatingSystem.IsWindows()) return;
        Assert.Equal(drive, WindowsConnections.Inspect(@"Z:\file", _ => drive,
            _ => throw new InvalidOperationException(), _ => throw new InvalidOperationException()));
    }

    [Theory]
    [InlineData(@"\\.\pipe\data")]
    [InlineData(@"\\?\GLOBALROOT\Device\sample")]
    [InlineData(@"\\files.invalid\IPC$\file")]
    [InlineData(@"\\files.invalid\pipe\file")]
    [InlineData(@"\\files.invalid")]
    public void RejectsInvalidAndDevicePathsBeforeRequestingAnyConnection(string path)
    {
        if (!OperatingSystem.IsWindows()) return;
        Assert.Equal(StorageState.Unavailable, WindowsConnections.Inspect(path,
            _ => throw new InvalidOperationException(), _ => throw new InvalidOperationException(),
            _ => throw new InvalidOperationException()));
    }

    [Theory]
    [InlineData(0, StorageState.Remote)]
    [InlineData(32, StorageState.Remote)]
    [InlineData(53, StorageState.Disconnected)]
    [InlineData(64, StorageState.Disconnected)]
    [InlineData(67, StorageState.Disconnected)]
    [InlineData(1231, StorageState.Disconnected)]
    [InlineData(1201, StorageState.Disconnected)]
    [InlineData(121, StorageState.Unresponsive)]
    [InlineData(1460, StorageState.Unresponsive)]
    [InlineData(5, StorageState.Denied)]
    [InlineData(1326, StorageState.Denied)]
    [InlineData(87, StorageState.Unavailable)]
    public void ActualShareAccessDetectsStaleConnectionsAndDistinguishesDenial(int code, StorageState expected)
    {
        if (!OperatingSystem.IsWindows()) return;
        Assert.Equal(expected, WindowsConnections.Inspect(Sample, _ => throw new InvalidOperationException(),
            _ => StorageState.Remote, path =>
            {
                Assert.Equal(Sample, path);
                return code;
            }));
    }

    [Theory]
    [InlineData(0, StorageState.Remote)]
    [InlineData(53, StorageState.Disconnected)]
    public void MissingFileOrNewFolderIsNotAConnectionFailureWhenShareIsAvailable(int result, StorageState expected)
    {
        if (!OperatingSystem.IsWindows()) return;
        var seen = new List<string>();
        var state = WindowsConnections.Inspect(Sample, _ => throw new InvalidOperationException(),
            _ => StorageState.Remote, path =>
            {
                seen.Add(path);
                return path == Sample ? 3 : result;
            });
        Assert.Equal(expected, state);
        Assert.Equal([Sample, Share], seen);
    }

    [Fact]
    public async Task MissingDriveUsesRealWindowsProviderWithoutContactingAShare()
    {
        if (!OperatingSystem.IsWindows()) return;
        var drives = Environment.GetLogicalDrives();
        var unused = Enumerable.Range('D', 23).Select(i => $@"{(char)i}:\")
            .FirstOrDefault(name => !drives.Contains(name, StringComparer.OrdinalIgnoreCase));
        if (unused == null) return;
        var failure = await Assert.ThrowsAsync<StorageException>(() => new StorageAccess().CheckAsync(unused));
        Assert.Contains(failure.State, new[] { StorageState.Disconnected, StorageState.Unavailable });
    }

    [Fact]
    public async Task LocalStorageCanUseRealProvider()
    {
        var storage = new StorageAccess();
        var file = FileAt("sample.txt");
        Assert.Equal(StorageState.Local, await storage.CheckAsync(file));
        await storage.WriteAsync(file, () => File.WriteAllText(file, "local"));
        Assert.Equal("local", await storage.ReadAsync(file, () => File.ReadAllText(file)));
    }

    [Theory]
    [InlineData(StorageState.Disconnected)]
    [InlineData(StorageState.Denied)]
    [InlineData(StorageState.Unavailable)]
    public async Task PreflightStopsReadsAndWritesWithoutRevealingTheTargetAndAllowsRetry(StorageState initial)
    {
        int calls = 0;
        var state = initial;
        var access = new StorageAccess(_ => state);
        var error = await Assert.ThrowsAsync<StorageException>(() => access.ReadAsync(Sample, () => ++calls));
        Assert.Equal(initial, error.State);
        Assert.DoesNotContain(Sample, error.ToString());
        await Assert.ThrowsAsync<StorageException>(() => access.WriteAsync(Sample, () => ++calls));
        Assert.Equal(0, calls);
        state = StorageState.Remote;
        Assert.Equal(1, await access.ReadAsync(Sample, () => ++calls));
    }

    [Fact]
    public async Task ABlockedOsCallIsNotTreatedAsProofOfDisconnectionAndConcurrentRetriesShareOneProbe()
    {
        int checks = 0;
        using var release = new ManualResetEventSlim();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var access = new StorageAccess(_ =>
        {
            Interlocked.Increment(ref checks);
            started.SetResult();
            release.Wait(TimeSpan.FromSeconds(10));
            finished.SetResult();
            return StorageState.Remote;
        }, TimeSpan.FromMilliseconds(100));
        try
        {
            var first = access.ReadAsync(Sample, () => ThrowUnexpected());
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var second = access.WriteAsync(Sample, () => ThrowUnexpected());
            foreach (var task in new[] { first, second })
            {
                var ex = await Assert.ThrowsAsync<StorageException>(() => task);
                Assert.Equal(StorageState.Unresponsive, ex.State);
                Assert.Contains("確認できません", ex.Message);
            }
            Assert.Equal(1, checks);
        }
        finally
        {
            release.Set();
            await finished.Task.WaitAsync(TimeSpan.FromSeconds(5));
        }

        static int ThrowUnexpected() => throw new InvalidOperationException("Unexpected file I/O");
    }

    [Fact]
    public async Task SlowAccessibleReadsAreNotSubjectToTheProbeTimeout()
    {
        int checks = 0;
        var access = new StorageAccess(_ => { Interlocked.Increment(ref checks); return StorageState.Remote; },
            TimeSpan.FromMilliseconds(250), TimeSpan.FromMilliseconds(30));
        var result = await access.ReadAsync(Sample, () => { Thread.Sleep(450); return "complete"; });
        Assert.Equal("complete", result);
        Assert.True(checks > 1);
    }

    [Fact]
    public async Task RechecksDuringReadsCancelAbandonedWorkAndNeverPublishLateResults()
    {
        int checks = 0;
        var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var access = new StorageAccess(_ => Interlocked.Increment(ref checks) == 1 ?
            StorageState.Remote : StorageState.Disconnected, recheck: TimeSpan.FromMilliseconds(100));
        var ex = await Assert.ThrowsAsync<StorageException>(() => access.ReadAsync(Sample, cancellation =>
        {
            try
            {
                while (!cancellation.IsCancellationRequested) Thread.Sleep(10);
                return "late result";
            }
            finally { stopped.SetResult(); }
        }));
        Assert.Equal(StorageState.Disconnected, ex.State);
        await stopped.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task MidOperationWin32ErrorsAndUserCancellationAreDifferent()
    {
        var access = new StorageAccess(_ => StorageState.Remote);
        static int Read() => throw new IOException("sensitive target", unchecked((int)0x80070040));
        var ex = await Assert.ThrowsAsync<StorageException>(() => access.ReadAsync(Sample, Read));
        Assert.Equal(StorageState.Disconnected, ex.State);
        Assert.DoesNotContain("sensitive target", ex.ToString());
        await Assert.ThrowsAsync<StorageException>(() => access.WriteAsync(Sample, Read));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            access.ReadAsync(Sample, Read, new CancellationToken(true)));
        await Assert.ThrowsAsync<FileNotFoundException>(() =>
            access.ReadAsync<int>(Sample, () => throw new FileNotFoundException()));
    }
}
