[CmdletBinding()]
param([ValidateSet("win-x64", "win-arm64")][string[]]$Runtimes = @("win-arm64", "win-x64"))

$ErrorActionPreference = "Stop"
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
$root = Split-Path -Parent $PSScriptRoot
$artifacts = Join-Path $root "artifacts"

function Find-ApplicationElement([System.Windows.Automation.AutomationElement] $Window, [string] $Id) {
    $condition = [System.Windows.Automation.PropertyCondition]::new(
        [System.Windows.Automation.AutomationElement]::AutomationIdProperty, $Id)
    $end = [DateTime]::UtcNow.AddSeconds(12)
    do {
        $element = $Window.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $condition)
        if ($element -and $element.Current.IsEnabled) { return $element }
        Start-Sleep -Milliseconds 120
    } while ([DateTime]::UtcNow -lt $end)
    throw "Missing or disabled control: $Id"
}

foreach ($rid in $Runtimes) {
    $inputExe = Join-Path $artifacts "$rid/StandardCsvAnonymize.exe"
    $sandbox = Join-Path $artifacts ("portable-" + [guid]::NewGuid().ToString("N"))
    $null = New-Item -Path $sandbox -ItemType Directory
    $exe = Join-Path $sandbox "StandardCsvAnonymize.exe"
    $prefs = Join-Path $sandbox "setting.json"
    $items = Join-Path $sandbox "personal-items.json"
    $process = $null
    try {
        Copy-Item -LiteralPath $inputExe -Destination $exe
        Set-Content -LiteralPath $prefs -Encoding ascii -Value '{"schemaVersion":1,"sampleSize":147,"autoApply":false,"layoutFolder":"Layouts"}'
        Set-Content -LiteralPath $items -Encoding ascii -Value '{"schemaVersion":1,"items":[{"name":"DEMO_NOTE","category":"Caution","match":"Exact"}]}'
        # Start away from the EXE. Inspect only this new process and its temporary profile.
        $process = Start-Process -FilePath $exe -WorkingDirectory $root -WindowStyle Hidden -PassThru
        $end = [DateTime]::UtcNow.AddSeconds(45)
        do {
            Start-Sleep -Milliseconds 200
            $process.Refresh()
            if ($process.HasExited) { throw "$rid exited during portable startup" }
        } until ($process.MainWindowHandle -ne 0 -or [DateTime]::UtcNow -gt $end)
        if ($process.MainWindowHandle -eq 0) { throw "$rid missing window" }
        $window = [System.Windows.Automation.AutomationElement]::FromHandle($process.MainWindowHandle)
        if ($window.Current.ProcessId -ne $process.Id) { throw "Wrong test window" }
        $select = [System.Windows.Automation.SelectionItemPattern]::Pattern
        $value = [System.Windows.Automation.ValuePattern]::Pattern
        foreach ($id in "OpenFirstFolder", "Groups", "ReloadGroups") {
            $null = Find-ApplicationElement $window $id
        }
        (Find-ApplicationElement $window "DictionaryTab").GetCurrentPattern($select).Select()
        $null = Find-ApplicationElement $window "NewGroup"
        (Find-ApplicationElement $window "SettingsTab").GetCurrentPattern($select).Select()
        $sample = (Find-ApplicationElement $window "Sample").GetCurrentPattern($value).Current.Value
        if ($sample -ne "147") { throw "$rid did not load adjacent setting.json" }
        (Find-ApplicationElement $window "LayoutTab").GetCurrentPattern($select).Select()
        $folder = (Find-ApplicationElement $window "Folder").GetCurrentPattern($value).Current.Value
        if ($folder -ne (Join-Path $sandbox "Layouts")) { throw "$rid wrong relative folder" }
        (Find-ApplicationElement $window "PersonalTab").GetCurrentPattern($select).Select()
        $count = (Find-ApplicationElement $window "NameCount").Current.Name
        if ($count -notmatch '^1\s') { throw "$rid did not load adjacent personal-items.json" }
        $null = $process.CloseMainWindow()
        if (-not $process.WaitForExit(12000) -or $process.ExitCode -ne 0) { throw "$rid failed to exit" }
        "$rid portable EXE passed: dictionary page and folder controls, 147 rows, relative layout directory, one caution term"
    }
    finally {
        if ($process) {
            if (-not $process.HasExited) { $process.Kill(); $process.WaitForExit() }
            $process.Dispose()
        }
        # The x64 emulator may hold the executable briefly after the process exits.
        foreach ($file in @($prefs, $items, $exe)) {
            $until = [DateTime]::UtcNow.AddSeconds(15)
            while (Test-Path -LiteralPath $file -PathType Leaf) {
                try { Remove-Item -LiteralPath $file; break }
                catch {
                    if ([DateTime]::UtcNow -ge $until) { throw }
                    Start-Sleep -Milliseconds 250
                }
            }
        }
        [System.IO.Directory]::Delete($sandbox, $false)
    }
}
