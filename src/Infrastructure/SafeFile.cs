using System.Runtime.InteropServices;
using StandardCsvAnonymize.Core;
using Microsoft.Win32.SafeHandles;

namespace StandardCsvAnonymize.Infrastructure;

internal static class WriteGuard
{
    // Create the lock atomically. A pre-existing file or link is never ours to delete on close.
    public static FileStream Acquire(string folder, string file, string label)
    {
        Directory.CreateDirectory(folder);
        try
        {
            return new FileStream(Path.Combine(folder, file), FileMode.CreateNew,
                FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
        }
        catch (IOException e) when (!StorageAccess.IsNetworkError(e))
        {
            throw new UserError($"{label}をロックできません。保存先を確認し、少し待ってから再試行してください。");
        }
    }
}

internal readonly record struct FileStamp(uint Volume, ulong Index, long Size, long Modified)
{
    [StructLayout(LayoutKind.Sequential)]
    private struct FileInfo
    {
        public uint Attributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME Created, Accessed, Modified;
        public uint Volume, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle handle, out FileInfo info);

    public static FileStamp Get(FileStream file)
    {
        if (!GetFileInformationByHandle(file.SafeFileHandle, out var info))
            throw new UserError("ファイルの識別情報を確認できません。ローカルディスクを指定してください。");
        return new(info.Volume, ((ulong)info.IndexHigh << 32) | info.IndexLow,
            file.Length, ((long)info.Modified.dwHighDateTime << 32) | (uint)info.Modified.dwLowDateTime);
    }

    public bool SameFile(FileStamp other) => Volume == other.Volume && Index == other.Index;
}

// Capture the destination before asking for overwrite approval, then recheck before commit.
public sealed class Destination
{
    public string Path { get; }
    public bool Exists => _expected != null;
    private readonly FileStamp? _expected;

    public Destination(string path)
    {
        Path = System.IO.Path.GetFullPath(path);
        if (Path.AsSpan(System.IO.Path.GetPathRoot(Path)!.Length).Contains(':') ||
            Path.EndsWith(' ') || Path.EndsWith('.'))
            throw new UserError("出力ファイル名が不正です。");
        _expected = Inspect();
    }

    private FileStamp? Inspect()
    {
        try
        {
            var attributes = File.GetAttributes(Path);
            if ((attributes & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
                throw new UserError("出力先には通常のファイルを指定してください。");
            using var existing = File.Open(Path, FileMode.Open, FileAccess.Read, FileShare.Read);
            return FileStamp.Get(existing);
        }
        catch (FileNotFoundException) { return null; }
    }

    internal void Check(bool overwrite, FileStamp? input = null)
    {
        if (input is { } source && _expected is { } target && source.SameFile(target))
            throw new UserError("元の CSV と同じファイルには出力できません。");
        if (Exists && !overwrite) throw new UserError("既存ファイルの上書き確認が必要です。");
        if (Inspect() != _expected) throw new UserError("出力先が変更されました。もう一度選択してください。");
    }

    internal void Write(Action<FileStream> write, bool overwrite, CancellationToken token = default,
        FileStamp? input = null)
    {
        token.ThrowIfCancellationRequested();
        Check(overwrite, input);
        var temp = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(Path)!, $".standardcsv-{Guid.NewGuid():N}.tmp");
        bool created = false;
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536))
            {
                created = true;
                write(stream);
                stream.Flush(flushToDisk: true);
            }
            Check(overwrite, input);
            token.ThrowIfCancellationRequested();
            File.Move(temp, Path, overwrite: Exists);
            created = false;
        }
        finally
        {
            if (created)
            {
                try { File.Delete(temp); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    throw new UserError("一時ファイルを削除できませんでした。出力先の .standardcsv-*.tmp を確認してください。");
                }
            }
        }
    }
}
