#Requires -Version 5.1
# UIA regression for navigation across the three sections + settings dialog:
# lazy performance VM, section switching, custom polling intervals taking effect
# immediately, invalid input rejected, and clean window close. ASCII-only on purpose.
param([string]$Exe = '')

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes

$root = [System.Windows.Automation.AutomationElement]::RootElement
$repo = Split-Path -Parent $PSScriptRoot
if ([string]::IsNullOrWhiteSpace($Exe)) {
    $exe = Join-Path $repo 'publish\TaskMgrLite.exe'
}
else {
    $exe = (Resolve-Path $Exe).Path
}
if (-not (Test-Path $exe)) { throw "not found: $exe (run scripts\build.ps1 first)" }

$settingsDir = Join-Path $env:LOCALAPPDATA 'TaskMgrLite'
$settingsFile = Join-Path $settingsDir 'settings.json'
$hadSettings = Test-Path $settingsFile
$settingsBackup = $null
if ($hadSettings) { $settingsBackup = [System.IO.File]::ReadAllBytes($settingsFile) }
if ($hadSettings) { Remove-Item $settingsFile -Force }

function Find-ById($window, [string]$id) {
    $cond = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::AutomationIdProperty, $id)
    return $window.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $cond)
}

function Find-MainWindow([int]$processId) {
    for ($i = 0; $i -lt 150; $i++) {
        Start-Sleep -Milliseconds 100
        $cond = New-Object System.Windows.Automation.PropertyCondition(
            [System.Windows.Automation.AutomationElement]::ProcessIdProperty, $processId)
        $windows = $root.FindAll([System.Windows.Automation.TreeScope]::Children, $cond)
        for ($j = 0; $j -lt $windows.Count; $j++) {
            $window = $windows[$j]
            if ($window.Current.ClassName -ne 'Window') { continue }
            if ($null -eq (Find-ById $window 'ProcessList')) { continue }
            return $window
        }
    }
    throw 'main window not found'
}

function Find-SettingsDialog([int]$processId) {
    $cond = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::ProcessIdProperty, $processId)
    $windows = $root.FindAll([System.Windows.Automation.TreeScope]::Children, $cond)
    for ($j = 0; $j -lt $windows.Count; $j++) {
        $window = $windows[$j]
        if ($window.Current.ClassName -ne 'Window') { continue }
        if ($null -eq (Find-ById $window 'ProcessIntervalBox')) { continue }
        return $window
    }
    return $null
}

function Wait-Dialog([int]$processId, [int]$tries = 50) {
    for ($i = 0; $i -lt $tries; $i++) {
        $dialog = Find-SettingsDialog $processId
        if ($null -ne $dialog) { return $dialog }
        Start-Sleep -Milliseconds 100
    }
    return $null
}

function Select-Element($element) {
    $pattern = [System.Windows.Automation.SelectionItemPattern]$element.GetCurrentPattern(
        [System.Windows.Automation.SelectionItemPattern]::Pattern)
    $pattern.Select()
}

function Invoke-Pattern($element) {
    $pattern = [System.Windows.Automation.InvokePattern]$element.GetCurrentPattern(
        [System.Windows.Automation.InvokePattern]::Pattern)
    $pattern.Invoke()
}

function Get-Value($element) {
    $pattern = [System.Windows.Automation.ValuePattern]$element.GetCurrentPattern(
        [System.Windows.Automation.ValuePattern]::Pattern)
    return $pattern.Current.Value
}

function Set-Value($element, [string]$value) {
    $pattern = [System.Windows.Automation.ValuePattern]$element.GetCurrentPattern(
        [System.Windows.Automation.ValuePattern]::Pattern)
    $pattern.SetValue($value)
}

function Assert-True([bool]$condition, [string]$message) {
    if (-not $condition) { throw $message }
}

function Wait-ByName($window, [string]$id, [string]$pattern, [int]$tries = 30) {
    for ($i = 0; $i -lt $tries; $i++) {
        $element = Find-ById $window $id
        if ($null -ne $element -and $element.Current.Name -match $pattern) { return $element }
        Start-Sleep -Milliseconds 100
    }
    $seen = Find-ById $window $id
    $text = if ($null -ne $seen) { $seen.Current.Name } else { '<missing>' }
    throw "waiting for $id matching [$pattern] timed out, last=[$text]"
}

function Wait-Until([scriptblock]$probe, [string]$what, [int]$tries = 30) {
    for ($i = 0; $i -lt $tries; $i++) {
        if (& $probe) { return }
        Start-Sleep -Milliseconds 100
    }
    throw "waiting for $what timed out"
}

function Close-Gracefully($app) {
    if ($null -eq $app -or $app.HasExited) { return $true }
    $app.CloseMainWindow() | Out-Null
    if (-not $app.WaitForExit(5000)) {
        $app.Kill()
        return $false
    }
    return $true
}

$app = $null
$exitCode = 0

try {
    $app = Start-Process -FilePath $exe -PassThru
    $window = Find-MainWindow $app.Id

    # Wait for real data so ProcessCount is meaningful.
    Wait-ByName $window 'ProcessCount' '\d+' 60 > $null
    $processBefore = (Find-ById $window 'ProcessCount').Current.Name
    Assert-True ($processBefore -match '^\d+') "process count not numeric: $processBefore"

    # 1) Enter performance view: lazily created and started, default 1Hz labels.
    Select-Element (Find-ById $window 'NavPerformance')
    $perfStatus = Wait-ByName $window 'PerformanceStatus' '1Hz' 40
    $perfText = $perfStatus.Current.Name
    Assert-True ($perfText -match '0\.5?|1s' -or $perfText -match '1Hz') "unexpected perf status: $perfText"
    $windowLabel = Wait-ByName $window 'PerformanceWindowLabel' '60' 20
    Assert-True ($windowLabel.Current.Name -match '60') "unexpected window label: $($windowLabel.Current.Name)"

    # 2) Switch to network view: performance view must disappear from the tree;
    #    port list must appear and keep the default 2Hz label.
    Select-Element (Find-ById $window 'NavNetwork')
    Wait-Until { $null -ne (Find-ById $window 'PortList') -and $null -eq (Find-ById $window 'PerformanceStatus') } 'network view swap'
    $portStatus = Wait-ByName $window 'PortStatus' '2Hz' 40
    Assert-True ($portStatus.Current.Name -match '2Hz') "unexpected port status: $($portStatus.Current.Name)"

    # 3) Performance view again: same lazy VM reused and still shows its status.
    Select-Element (Find-ById $window 'NavPerformance')
    Wait-Until { $null -eq (Find-ById $window 'PortList') -and $null -ne (Find-ById $window 'PerformanceStatus') } 'performance view back'
    # 4) Back to processes: process collection survives.
    Select-Element (Find-ById $window 'NavProcesses')
    Wait-Until { $null -eq (Find-ById $window 'PerformanceStatus') -and $null -ne (Find-ById $window 'ProcessList') } 'process view back'
    $processBack = (Find-ById $window 'ProcessCount').Current.Name
    Assert-True ($processBack -match '^\d+') "process list empty after round trip: $processBack"

    # 5) Open settings dialog (defaults because the settings file was moved aside).
    Invoke-Pattern (Find-ById $window 'NavSettings')
    $dialog = Wait-Dialog $app.Id
    Assert-True ($null -ne $dialog) 'settings dialog did not open'

    $processBox = Find-ById $dialog 'ProcessIntervalBox'
    $networkBox = Find-ById $dialog 'NetworkIntervalBox'
    $performanceBox = Find-ById $dialog 'PerformanceIntervalBox'
    Assert-True ((Get-Value $processBox) -eq '1000') "default process value: $(Get-Value $processBox)"
    Assert-True ((Get-Value $networkBox) -eq '500') "default network value: $(Get-Value $networkBox)"
    Assert-True ((Get-Value $performanceBox) -eq '1000') "default performance value: $(Get-Value $performanceBox)"

    # 5a) Invalid input is rejected and the dialog stays open.
    Set-Value $processBox '50'
    Invoke-Pattern (Find-ById $dialog 'SettingsSaveButton')
    Start-Sleep -Milliseconds 400
    $dialogStill = Find-SettingsDialog $app.Id
    Assert-True ($null -ne $dialogStill) 'dialog closed despite invalid input'
    $errorText = Find-ById $dialogStill 'SettingsError'
    Assert-True ($null -ne $errorText -and -not [string]::IsNullOrWhiteSpace($errorText.Current.Name)) 'no error shown for invalid input'

    # 5b) Valid custom intervals are saved and take effect immediately.
    Set-Value (Find-ById $dialogStill 'ProcessIntervalBox') '400'
    Set-Value (Find-ById $dialogStill 'NetworkIntervalBox') '350'
    Set-Value (Find-ById $dialogStill 'PerformanceIntervalBox') '500'
    Invoke-Pattern (Find-ById $dialogStill 'SettingsSaveButton')
    Wait-Until { $null -eq (Find-SettingsDialog $app.Id) } 'settings dialog to close' 30

    # Process header reflects 2.5Hz and toast reports success.
    Wait-ByName $window 'ModeText' '2\.5Hz' 30 > $null
    $toast = Wait-ByName $window 'ToastText' '.' 20
    Assert-True (-not [string]::IsNullOrWhiteSpace($toast.Current.Name)) 'toast text missing after save'

    # Persisted file contains the new intervals.
    Assert-True (Test-Path $settingsFile) 'settings file not written'
    $json = [System.IO.File]::ReadAllText($settingsFile)
    Assert-True ($json -match '"processIntervalMs":\s*400') 'persisted process interval wrong'
    Assert-True ($json -match '"networkIntervalMs":\s*350') 'persisted network interval wrong'
    Assert-True ($json -match '"performanceIntervalMs":\s*500') 'persisted performance interval wrong'

    # 6) Network view now polls at ~2.86Hz (350ms).
    Select-Element (Find-ById $window 'NavNetwork')
    $portStatusNew = Wait-ByName $window 'PortStatus' '2\.86Hz' 40
    Assert-True ($portStatusNew.Current.Name -match '2\.86Hz') "network interval not applied: $($portStatusNew.Current.Name)"

    # 7) Performance view now samples at 2Hz with 30s window (500ms * 60).
    Select-Element (Find-ById $window 'NavPerformance')
    $perfStatusNew = Wait-ByName $window 'PerformanceStatus' '2Hz' 40
    Assert-True ($perfStatusNew.Current.Name -match '0\.5s') "performance interval not applied: $($perfStatusNew.Current.Name)"
    $windowLabelNew = Wait-ByName $window 'PerformanceWindowLabel' '30' 20
    Assert-True ($windowLabelNew.Current.Name -match '30') "window label not updated: $($windowLabelNew.Current.Name)"

    # 8) Restore defaults via the dialog so the persisted state matches the backup.
    Select-Element (Find-ById $window 'NavProcesses')
    Wait-Until { $null -ne (Find-ById $window 'ProcessList') } 'processes after settings'
    Invoke-Pattern (Find-ById $window 'NavSettings')
    $dialog2 = Wait-Dialog $app.Id
    Assert-True ($null -ne $dialog2) 'settings dialog did not reopen'
    Set-Value (Find-ById $dialog2 'ProcessIntervalBox') '1000'
    Set-Value (Find-ById $dialog2 'NetworkIntervalBox') '500'
    Set-Value (Find-ById $dialog2 'PerformanceIntervalBox') '1000'
    Invoke-Pattern (Find-ById $dialog2 'SettingsSaveButton')
    Wait-Until { $null -eq (Find-SettingsDialog $app.Id) } 'settings dialog to close after restore' 30
    Wait-ByName $window 'ModeText' '1Hz' 30 > $null

    # 9) Closing the window exits cleanly (performance/dispose path does not hang).
    $clean = Close-Gracefully $app
    Assert-True $clean 'app did not exit within 5s after window close'
    Assert-True ($app.ExitCode -eq 0) "non-zero exit code after close: $($app.ExitCode)"

    Write-Host "PASS navigation round trip: processes -> performance -> network -> processes"
    Write-Host "PASS settings: defaults, invalid rejected, custom intervals applied (2.5Hz/2.86Hz/2Hz, 30s window)"
    Write-Host "PASS clean exit after close, exit code 0"
}
catch {
    $exitCode = 1
    Write-Host "FAIL performance/settings: $($_.Exception.Message)" -ForegroundColor Red
}
finally {
    if ($null -ne $app -and -not $app.HasExited) {
        $app.CloseMainWindow() | Out-Null
        Start-Sleep -Milliseconds 600
        if (-not $app.HasExited) { $app.Kill() }
    }

    # Restore the user's settings file exactly as it was before this test.
    try {
        if ($hadSettings) {
            $bytes = $settingsBackup
            [System.IO.File]::WriteAllBytes($settingsFile, $bytes)
        }
        elseif (Test-Path $settingsFile) {
            Remove-Item $settingsFile -Force
        }
    }
    catch {
        Write-Host "WARN could not restore settings file: $($_.Exception.Message)" -ForegroundColor Yellow
    }
}

exit $exitCode
