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

. "$PSScriptRoot/PortableCleanup.ps1"
Clear-PendingPortableCopies $artifacts "StandardCsvAnonymize.exe"

foreach ($rid in $Runtimes) {
    $inputExe = Join-Path $artifacts "$rid/StandardCsvAnonymize.exe"
    $sandbox = Join-Path $artifacts ("portable-" + [guid]::NewGuid().ToString("N"))
    $null = New-Item -Path $sandbox -ItemType Directory
    $exe = Join-Path $sandbox "StandardCsvAnonymize.exe"
    $prefs = Join-Path $sandbox "setting.json"
    $items = Join-Path $sandbox "personal-items.json"
    $layouts = Join-Path $sandbox "Layouts"
    $layout = Join-Path $layouts "11111111111141118111111111111111.layout.json"
    $dictionary = Join-Path $layouts "DEMO_DICT.group.json"
    $testFailure = $null
    $process = $null
    try {
        Copy-Item -LiteralPath $inputExe -Destination $exe
        Set-Content -LiteralPath $prefs -Encoding ascii -Value '{"schemaVersion":1,"sampleSize":147,"autoApply":false,"layoutFolder":"Layouts"}'
        Set-Content -LiteralPath $items -Encoding ascii -Value '{"schemaVersion":1,"items":[{"name":"DEMO_NOTE","category":"Caution","match":"Exact"}]}'
        $null = New-Item -Path $layouts -ItemType Directory
        Set-Content -LiteralPath $layout -Encoding ascii -Value '{"schemaVersion":1,"id":"11111111-1111-4111-8111-111111111111","name":"DEMO","savedAt":"2026-01-01T00:00:00Z","columns":[{"index":0,"header":"DEMO_CODE","method":"FixedValue","parameters":{"value":"before"}}]}'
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
        $null = Find-ApplicationElement $window "OpenFirstFolder"
        $refresh = Find-ApplicationElement $window "ReloadGroups"
        # The CSV picker has no selectable dictionary until the first file is added.
        $picker = $window.FindFirst([System.Windows.Automation.TreeScope]::Descendants,
            [System.Windows.Automation.PropertyCondition]::new(
                [System.Windows.Automation.AutomationElement]::AutomationIdProperty, "Groups"))
        if (!$picker -or $picker.Current.ControlType -ne [System.Windows.Automation.ControlType]::ComboBox -or
            $picker.Current.IsOffscreen -or $picker.Current.IsEnabled) {
            throw "$rid expected a visible, disabled dictionary picker in an empty library"
        }
        Set-Content -LiteralPath $dictionary -Encoding ascii -Value '{"schemaVersion":1,"name":"DEMO_DICT","savedAt":"2026-01-01T00:00:00Z","entries":[]}'
        $refresh.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
        $picker = Find-ApplicationElement $window "Groups"
        if ($picker.Current.ControlType -ne [System.Windows.Automation.ControlType]::ComboBox -or $picker.Current.IsOffscreen) {
            throw "$rid expected the updated dictionary picker on the CSV page"
        }
        # Exercise the actual bundled editor without opening a CSV or touching the user's layout folder.
        (Find-ApplicationElement $window "LibraryTab").GetCurrentPattern($select).Select()
        $grid = Find-ApplicationElement $window "Columns"
        $row = $grid.FindFirst([System.Windows.Automation.TreeScope]::Descendants,
            [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::ControlTypeProperty,
                [System.Windows.Automation.ControlType]::DataItem))
        if (-not $row) { throw "$rid missing layout column" }
        $row.GetCurrentPattern($select).Select()
        $parameter = (Find-ApplicationElement $window "Fixed").GetCurrentPattern($value)
        if ($parameter.Current.Value -ne 'before') { throw "$rid wrong layout parameter" }
        $parameter.SetValue('after')
        (Find-ApplicationElement $window "Save").GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
        $end = [DateTime]::UtcNow.AddSeconds(12)
        do {
            Start-Sleep -Milliseconds 120
            $saved = Get-Content -LiteralPath $layout -Raw -Encoding utf8 | ConvertFrom-Json
        } until ($saved.columns[0].parameters.value -eq 'after' -or [DateTime]::UtcNow -gt $end)
        if ($saved.columns[0].parameters.value -ne 'after' -or $saved.columns[0].header -ne 'DEMO_CODE') {
            throw "$rid layout editor did not persist the updated parameter"
        }
        (Find-ApplicationElement $window "DictionaryTab").GetCurrentPattern($select).Select()
        $null = Find-ApplicationElement $window "NewGroup"
        $null = Find-ApplicationElement $window "RefreshButton"
        (Find-ApplicationElement $window "SettingsTab").GetCurrentPattern($select).Select()
        $sample = (Find-ApplicationElement $window "SampleNote").Current.Name
        if ($sample -notmatch "147") { throw "$rid did not load adjacent setting.json" }
        (Find-ApplicationElement $window "LayoutTab").GetCurrentPattern($select).Select()
        $folder = (Find-ApplicationElement $window "Folder").GetCurrentPattern($value).Current.Value
        if ($folder -ne (Join-Path $sandbox "Layouts")) { throw "$rid wrong relative folder" }
        (Find-ApplicationElement $window "PersonalTab").GetCurrentPattern($select).Select()
        $count = (Find-ApplicationElement $window "NameCount").Current.Name
        if ($count -notmatch '^1\s') { throw "$rid did not load adjacent personal-items.json" }
        $null = $process.CloseMainWindow()
        if (-not $process.WaitForExit(12000) -or $process.ExitCode -ne 0) { throw "$rid failed to exit" }
    }
    catch {
        $testFailure = $_
        throw
    }
    finally {
        try {
            if ($process) {
                try {
                    if (-not $process.HasExited) { $process.Kill(); $process.WaitForExit() }
                }
                finally { $process.Dispose() }
            }
            foreach ($file in @($prefs, $items, $layout, $dictionary)) {
                if (Test-Path -LiteralPath $file -PathType Leaf) { Remove-PortableFile $file }
            }
            if (Test-Path -LiteralPath $layouts) { [IO.Directory]::Delete($layouts, $false) }
            # Windows on Arm can retain the x64 image after a successful exit.
            try { Remove-PortableFile $exe }
            catch {
                $deleteFailure = $_
                try {
                    $marker = Join-Path $sandbox '.pending-delete'
                    $bytes = [Text.Encoding]::ASCII.GetBytes((Get-FileHash -LiteralPath $inputExe).Hash)
                    $stream = [IO.File]::Open($marker, 'CreateNew', 'Write', 'None')
                    try { $stream.Write($bytes, 0, $bytes.Length) }
                    finally { $stream.Dispose() }
                }
                catch { Write-Warning "Could not mark the test copy for later cleanup" }
                throw $deleteFailure
            }
            [IO.Directory]::Delete($sandbox, $false)
        }
        catch {
            $message = "$rid portable cleanup failed ($([IO.Path]::GetFileName($sandbox))): $($_.Exception.Message)"
            if (!$testFailure) { throw $message }
            Write-Warning $message
        }
    }
    "$rid portable EXE passed: dictionary discovery and reload, layout editing, folder controls, legacy sample size, relative layout directory, one caution term, cleanup"
}
