#requires -Version 7.6
[CmdletBinding()]
param([ValidateSet("win-x64", "win-arm64")][string[]]$Runtimes = @("win-arm64", "win-x64"))

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$sdk = Join-Path (Split-Path -Parent (Get-Command dotnet).Source) "sdk/$(dotnet --version)"
$hostModel = [Reflection.Assembly]::LoadFrom((Join-Path $sdk "Microsoft.NET.HostModel.dll"))
$bundler = $hostModel.GetType("Microsoft.NET.HostModel.Bundle.Bundler", $true)

# Compare byte sequences in either encoding, even at odd offsets. Do not print matched values.
$profilePath = [Environment]::GetFolderPath([Environment+SpecialFolder]::UserProfile)
$privateValues = @($profilePath, $profilePath.Replace('\','/'), $profilePath.Replace('\','\\'))
if (Get-Command git -ErrorAction SilentlyContinue) {
    $email = git config --global --get user.email
    if ($email -and $email -notmatch '@users\.noreply\.github\.com$') { $privateValues += $email }
}
$patterns = foreach ($privateValue in $privateValues) {
    if ([string]::IsNullOrWhiteSpace($privateValue)) { continue }
    foreach ($encoding in [Text.Encoding]::UTF8, [Text.Encoding]::Unicode) {
        [Text.Encoding]::Latin1.GetString($encoding.GetBytes($privateValue))
    }
}

function Test-ApplicationBytes([byte[]]$Bytes, [string]$Name) {
    $text = [Text.Encoding]::Latin1.GetString($Bytes)
    foreach ($pattern in $patterns) {
        if ($text.Contains($pattern, [StringComparison]::OrdinalIgnoreCase)) { throw "Local metadata in $Name" }
    }
    if ($Name.EndsWith('.dll')) {
        $pe = [Reflection.PortableExecutable.PEReader]::new([IO.MemoryStream]::new($Bytes, $false))
        try {
            foreach ($entry in $pe.ReadDebugDirectory()) {
                if ($entry.Type -in 'CodeView', 'EmbeddedPortablePdb') { throw "Debug symbols in $Name" }
            }
        }
        finally { $pe.Dispose() }
    }
}

function Read-ApplicationBytes([IO.BinaryReader]$Reader, [long]$Offset, [long]$Size, [long]$Compressed) {
    $Reader.BaseStream.Position = $Offset
    if ($Compressed -eq 0) { return ,$Reader.ReadBytes($Size) }
    $inputBytes = $Reader.ReadBytes($Compressed)
    $source = [IO.MemoryStream]::new($inputBytes, $false)
    $deflate = [IO.Compression.DeflateStream]::new($source, [IO.Compression.CompressionMode]::Decompress)
    try {
        $bytes = [byte[]]::new($Size)
        $deflate.ReadExactly($bytes, 0, $bytes.Length)
        if ($deflate.ReadByte() -ne -1) { throw "Unexpected assembly size" }
        return ,$bytes
    }
    finally { $deflate.Dispose(); $source.Dispose() }
}

foreach ($rid in $Runtimes) {
    $file = Join-Path $root "artifacts/$rid/StandardCsvAnonymize.exe"
    [long]$manifest = 0
    if (-not $bundler::IsBundle($file, [ref]$manifest)) { throw "$rid is not a single-file app" }
    $reader = [IO.BinaryReader]::new([IO.File]::OpenRead($file))
    try {
        $reader.BaseStream.Position = $manifest
        $major = $reader.ReadUInt32()
        $minor = $reader.ReadUInt32()
        if ($major -ne 6 -or $minor -ne 0) { throw "Review bundle format $major.$minor before publishing" }
        $count = $reader.ReadInt32()
        $null = $reader.ReadString() # Bundle ID
        $reader.BaseStream.Position += 40 # deps and runtimeconfig locations, then flags
        $firstEntry = $manifest
        $appFiles = @{}
        foreach ($i in 1..$count) {
            $offset = $reader.ReadInt64()
            $size = $reader.ReadInt64()
            $compressed = $reader.ReadInt64()
            $null = $reader.ReadByte() # File type
            $name = $reader.ReadString()
            $firstEntry = [Math]::Min($firstEntry, $offset)
            if ($name -notmatch '\.dll$' -and $name -notin 'StandardCsvAnonymize.runtimeconfig.json', 'StandardCsvAnonymize.deps.json') {
                throw "$rid has an unexpected bundled file at index $i"
            }
            if ($name -like 'StandardCsvAnonymize.*') { $appFiles.Add($name, @($offset, $size, $compressed)) }
        }
        $reader.BaseStream.Position = 0
        Test-ApplicationBytes $reader.ReadBytes($firstEntry) 'apphost'
        if ($appFiles.Count -ne 5) { throw "$rid has an unexpected number of application files" }
        foreach ($suffix in 'dll', 'Core.dll', 'Infrastructure.dll', 'runtimeconfig.json', 'deps.json') {
            $name = "StandardCsvAnonymize.$suffix"
            if (-not $appFiles.ContainsKey($name)) { throw "Missing $name" }
            $offset, $size, $compressed = $appFiles[$name]
            $bytes = Read-ApplicationBytes $reader $offset $size $compressed
            Test-ApplicationBytes $bytes $name
        }
        "$rid passed: $count bundle entries, no unexpected data files, local profile paths or application debug symbols"
    }
    finally { $reader.Dispose() }
}
