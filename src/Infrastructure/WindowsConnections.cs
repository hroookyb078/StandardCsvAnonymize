using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace StandardCsvAnonymize.Infrastructure;

// Only query the Windows session and the path selected by the user. No pings, port scans,
// credential prompts, drive mapping changes or separate connections to an external service.
internal sealed class WindowsConnections
{
    private const int NoNetwork = 1222;

    [DllImport("mpr.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int WNetGetConnectionW(string local, StringBuilder remote, ref int length);

    [DllImport("netapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int NetUseGetInfo(string? server, string connection, int level, out nint buffer);

    [DllImport("netapi32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int NetApiBufferFree(nint buffer);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, FileShare share, nint security,
        FileMode mode, uint flags, nint template);

    internal static StorageState Inspect(string path)
    {
        if (!OperatingSystem.IsWindows()) return StorageState.Local;
        return Inspect(path, Drive, Session, Probe);
    }

    internal static StorageState Inspect(string path, Func<string, StorageState> drive,
        Func<string, StorageState> session, Func<string, int> probe)
    {
        string full = Path.GetFullPath(path);
        string address = full;
        if (address.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase))
            address = @"\\" + address[8..];
        else if (address.StartsWith(@"\\?\", StringComparison.Ordinal))
        {
            address = address[4..];
            if (address.Length < 3 || address[1] != ':') return StorageState.Unavailable;
        }
        if (address.StartsWith(@"\\.\", StringComparison.Ordinal)) return StorageState.Unavailable;
        var root = Path.GetPathRoot(address)!;
        string connection;
        if (root.StartsWith(@"\\", StringComparison.Ordinal))
        {
            connection = root.TrimEnd('\\');
            if (connection.Length <= 2) return StorageState.Unavailable;
            var parts = connection[2..].Split('\\');
            if (parts.Length != 2 || parts.Any(string.IsNullOrWhiteSpace) ||
                parts[1].Equals("IPC$", StringComparison.OrdinalIgnoreCase) ||
                parts[1].Equals("pipe", StringComparison.OrdinalIgnoreCase)) return StorageState.Unavailable;
        }
        else
        {
            var type = drive(root);
            if (type != StorageState.Remote) return type;
            connection = root[..2];
        }

        var state = session(connection);
        if (state != StorageState.Remote) return state;

        // A drive may still be listed as connected after the server disappears. Check the
        // actual target with zero data access. A missing child may be a new file or folder.
        int result = probe(full);
        if (result is 2 or 3 && !Path.TrimEndingDirectorySeparator(address).Equals(
                Path.TrimEndingDirectorySeparator(root), StringComparison.OrdinalIgnoreCase))
            result = probe(Path.GetPathRoot(full)!);
        return result switch
        {
            0 or 32 or 33 => StorageState.Remote,
            _ => StorageAccess.NetworkFailure(result) ?? StorageState.Unavailable
        };
    }

    private static StorageState Drive(string root)
    {
        var type = new DriveInfo(root).DriveType;
        if (type is DriveType.Fixed or DriveType.Ram or DriveType.Removable or DriveType.CDRom)
            return StorageState.Local;
        int length = 512;
        var name = new StringBuilder(length);
        int status = WNetGetConnectionW(root[..2], name, ref length);
        // ERROR_MORE_DATA also means the mapping exists. Its name need not be retained.
        if (status is 0 or 234) return StorageState.Remote;
        return StorageAccess.NetworkFailure(status) ?? StorageState.Unavailable;
    }

    private static StorageState Session(string connection)
    {
        // Query the local redirector only. A first UNC access may have no existing session.
        int result = NetUseGetInfo(null, connection, 1, out var info);
        try
        {
            if (result == NoNetwork) return StorageState.Disconnected;
            if (result != 0 || info == 0) return StorageState.Remote;
            // USE_INFO_1.ui1_status follows three pointers. Do not read their contents.
            int status = Marshal.ReadInt32(info, IntPtr.Size * 3);
            return status switch
            {
                1 => StorageState.Unavailable,      // USE_PAUSED
                2 or 3 => StorageState.Disconnected, // USE_SESSLOST / USE_DISCONN / USE_NETERR
                _ => StorageState.Remote
            };
        }
        finally { if (info != 0) NetApiBufferFree(info); }
    }

    private static int Probe(string path)
    {
        const uint backupSemantics = 0x02000000; // Permit opening directories as well as files.
        using var handle = CreateFileW(path, 0, FileShare.ReadWrite | FileShare.Delete, 0, FileMode.Open,
            backupSemantics, 0);
        return handle.IsInvalid ? Marshal.GetLastWin32Error() : 0;
    }
}
