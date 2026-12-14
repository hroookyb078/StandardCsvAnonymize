[CmdletBinding()]
param([ValidateSet("win-x64", "win-arm64")][string[]]$Runtimes = @("win-arm64", "win-x64"))
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$oldRoot = $env:DOTNET_ROOT
$oldLookup = $env:DOTNET_MULTILEVEL_LOOKUP
$oldExtraction = $env:DOTNET_BUNDLE_EXTRACT_BASE_DIR
try {
    $env:DOTNET_ROOT = Join-Path $root "artifacts/no-shared-runtime"
    $env:DOTNET_MULTILEVEL_LOOKUP = "0"
    foreach ($rid in $Runtimes) {
        $exe = Join-Path $root "artifacts/$rid/StandardCsvAnonymize.exe"
        $env:DOTNET_BUNDLE_EXTRACT_BASE_DIR = Join-Path $root "artifacts/bundle-test/$rid"
        $process = Start-Process -FilePath $exe -WindowStyle Hidden -PassThru
        try {
            $end = [DateTime]::UtcNow.AddSeconds(45)
            do {
                Start-Sleep -Milliseconds 300
                $process.Refresh()
                if ($process.HasExited) { throw "$rid exited during startup: $($process.ExitCode)" }
                $runtime = $process.Modules | Where-Object ModuleName -eq 'coreclr.dll' | Select-Object -First 1
                $wpf = $process.Modules | Where-Object ModuleName -Like 'PresentationNative*.dll' | Select-Object -First 1
            } until (($wpf -and $process.MainWindowHandle -ne 0) -or [DateTime]::UtcNow -gt $end)
            if (-not $wpf -or $process.MainWindowHandle -eq 0 -or -not $process.Responding) {
                throw "$rid startup failed: window=$($process.MainWindowHandle), WPF=$($wpf.FileName), responding=$($process.Responding)"
            }
            # In a single-file app CoreCLR can be linked directly into the executable.
            if (-not $wpf.FileName.StartsWith($env:DOTNET_BUNDLE_EXTRACT_BASE_DIR, [StringComparison]::OrdinalIgnoreCase) -or
                ($runtime -and -not $runtime.FileName.StartsWith($env:DOTNET_BUNDLE_EXTRACT_BASE_DIR, [StringComparison]::OrdinalIgnoreCase))) {
                throw "$rid did not load its own runtime"
            }
            "$rid started with bundled WPF, window title: $($process.MainWindowTitle)"
            # The window rejects close requests while it is loading the layout library.
            $end = [DateTime]::UtcNow.AddSeconds(25)
            do {
                if ($process.WaitForExit(1000)) { break }
                $process.Refresh()
                $null = $process.CloseMainWindow()
            } until ($process.WaitForExit(1000) -or [DateTime]::UtcNow -gt $end)
            if (-not $process.HasExited -or $process.ExitCode -ne 0) {
                throw "$rid failed to exit normally (exited=$($process.HasExited), code=$($process.ExitCode))"
            }
        }
        finally {
            if (-not $process.HasExited) { $process.Kill() }
            $process.Dispose()
        }
    }
}
finally {
    $env:DOTNET_ROOT = $oldRoot
    $env:DOTNET_MULTILEVEL_LOOKUP = $oldLookup
    $env:DOTNET_BUNDLE_EXTRACT_BASE_DIR = $oldExtraction
}
