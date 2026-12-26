# Query only the failed test copy, and only after the app has exited.
function Get-PortableFileUsers([string] $Path) {
    try {
        if (-not ('PortableTest.FileUsers' -as [type])) {
            Add-Type -TypeDefinition @'
using System;
using System.Diagnostics;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace PortableTest {
    public static class FileUsers {
        [StructLayout(LayoutKind.Sequential)]
        private struct IoStatus { public IntPtr Status, Information; }

        [DllImport("ntdll.dll")]
        private static extern uint NtQueryInformationFile(SafeFileHandle file, out IoStatus status,
            [Out] byte[] buffer, int length, int informationClass);

        public static string Describe(SafeFileHandle file, int self) {
            var buffer = new byte[8192];
            IoStatus status;
            // FileProcessIdsUsingFileInformation: count followed by pointer-aligned IDs.
            if (NtQueryInformationFile(file, out status, buffer, buffer.Length, 47) != 0)
                return "unavailable";
            var names = new List<string>();
            int count = BitConverter.ToInt32(buffer, 0);
            for (int i = 0; i < count; i++) {
                int id = BitConverter.ToInt32(buffer, (i + 1) * IntPtr.Size);
                if (id == self) continue;
                try {
                    using (var process = Process.GetProcessById(id))
                        names.Add(process.ProcessName + " (" + id + ")");
                } catch { names.Add("PID " + id); }
            }
            return names.Count == 0 ? "none observed" : string.Join(", ", names);
        }
    }
}
'@
        }
        $stream = [IO.File]::Open($Path, 'Open', 'Read', 'ReadWrite, Delete')
        try { return [PortableTest.FileUsers]::Describe($stream.SafeFileHandle, $PID) }
        finally { $stream.Dispose() }
    }
    catch { return 'unavailable' }
}

function Remove-PortableFile([string] $Path, [int] $TimeoutSeconds = 120) {
    $timer = [Diagnostics.Stopwatch]::StartNew()
    $reported = $false
    $deadline = $TimeoutSeconds
    while ($true) {
        try {
            [IO.File]::Delete($Path)
            if ($reported) { Write-Verbose "Removed after $($timer.ElapsedMilliseconds) ms" }
            return
        }
        catch [UnauthorizedAccessException], [IO.IOException] {
            $code = $_.Exception.GetBaseException().HResult
            $expired = $timer.Elapsed.TotalSeconds -ge $deadline
            if ($expired -or (!$reported -and $timer.Elapsed.TotalSeconds -ge 15)) {
                $elapsed = $timer.ElapsedMilliseconds
                $users = Get-PortableFileUsers $Path
                $detail = "Cleanup delayed for $(Split-Path -Leaf $Path), $elapsed ms, HRESULT $('{0:X8}' -f $code), users: $users"
                if ($expired) {
                    # A busy Windows on Arm host can spend minutes translating a new x64 image.
                    # Never extend the wait for an unknown owner or for a running application.
                    if ($deadline -ne 120 -or $Path -notlike '*.exe' -or
                        $users -notmatch '^(?:XtaCache|xtac64se) \(\d+\)(?:, (?:XtaCache|xtac64se) \(\d+\))*$') {
                        throw $detail
                    }
                    $deadline = 600
                    $detail += "; waiting up to $deadline seconds total for the emulator cache"
                }
                Write-Warning $detail
                $reported = $true
            }
            Start-Sleep -Milliseconds 500
        }
    }
}

# Only a completed cleanup attempt can mark a folder. Never sweep arbitrary test directories.
function Clear-PendingPortableCopies([string] $Artifacts, [string] $ExeName) {
    foreach ($dir in Get-ChildItem -LiteralPath $Artifacts -Directory -Filter 'portable-*') {
        if ($dir.Name -cnotmatch '^portable-[0-9a-f]{32}$' -or
            $dir.Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)) { continue }
        $marker = Join-Path $dir.FullName '.pending-delete'
        $copy = Join-Path $dir.FullName $ExeName
        if (!(Test-Path -LiteralPath $marker -PathType Leaf)) { continue }
        try {
            $files = @(Get-ChildItem -LiteralPath $dir.FullName -Force)
            if ($files.Count -ne 2 -or @($files | Where-Object {
                $_.PSIsContainer -or $_.Name -cnotin @('.pending-delete', $ExeName) -or
                $_.Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)
            }).Count) { continue }
            if ((Get-Item -LiteralPath $marker -Force).Length -ne 64 -or
                [IO.File]::ReadAllText($marker) -cne (Get-FileHash -LiteralPath $copy).Hash) { continue }
            [IO.File]::Delete($copy)
            [IO.File]::Delete($marker)
            [IO.Directory]::Delete($dir.FullName, $false)
        }
        catch { Write-Warning "Previous test cleanup still pending for $($dir.Name)" }
    }
}
