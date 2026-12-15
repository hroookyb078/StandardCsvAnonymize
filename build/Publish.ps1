[CmdletBinding()]
param([switch]$NoRestore)
$ErrorActionPreference = 'Stop'
Push-Location (Split-Path -Parent $PSScriptRoot)
try {
    if (-not $NoRestore) {
        dotnet restore StandardCsvAnonymize.slnx -m:1
        if ($LASTEXITCODE -ne 0) { throw 'Restore failed' }
    }
    $digests = foreach ($rid in @('win-arm64', 'win-x64')) {
        $folder = Join-Path 'artifacts' $rid
        # Recompile all project references. A previous incremental build may still contain
        # embedded debug documents with absolute workstation paths.
        $options = @('src/App/App.csproj', '-c', 'Release', '-r', $rid, '--self-contained', 'true',
            '--no-restore', '-m:1', '-p:UseSharedCompilation=false', '-p:ContinuousIntegrationBuild=true',
            '-p:DebugType=none', '-p:DebugSymbols=false')
        dotnet build @options --no-incremental | Out-Host
        if ($LASTEXITCODE -ne 0) { throw "Clean build failed for $rid" }
        dotnet publish @options --no-build -o $folder | Out-Host
        if ($LASTEXITCODE -ne 0) { throw "Publish failed for $rid" }
        $files = @(Get-ChildItem -LiteralPath $folder -File -Recurse -Force)
        if ($files.Count -ne 1 -or $files[0].Name -ne 'StandardCsvAnonymize.exe') {
            throw "Unexpected output in $folder"
        }
        $hash = Get-FileHash -LiteralPath $files[0].FullName -Algorithm SHA256
        "$($hash.Hash)  $rid/StandardCsvAnonymize.exe"
    }
    Set-Content -LiteralPath 'artifacts/SHA256SUMS.txt' -Value $digests -Encoding ascii
    $digests
}
finally { Pop-Location }
