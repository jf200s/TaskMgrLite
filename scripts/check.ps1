#Requires -Version 5.1
# One command per iteration: build -> selftest -> one real startup sample.
# Exits non-zero as soon as a step fails, so the next thing to fix is obvious.
# ASCII-only on purpose.
param(
    [switch]$NoBuild,
    [switch]$Ui,
    [int]$StartupRuns = 1
)

$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $PSScriptRoot
$exe  = Join-Path $root 'publish\TaskMgrLite.exe'
$testsExe = Join-Path $root 'tests\TaskMgrLite.Tests\bin\Release\net11.0-windows\TaskMgrLite.Tests.exe'

Write-Host "`n== file size ==" -ForegroundColor Cyan
& (Join-Path $PSScriptRoot 'check-file-size.ps1')
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

if (-not $NoBuild) {
    & (Join-Path $PSScriptRoot 'build.ps1')
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}

if (-not (Test-Path $exe)) { throw "not found: $exe" }
if (-not (Test-Path $testsExe)) { throw "not found: $testsExe" }

Write-Host "`n== selftest ==" -ForegroundColor Cyan
$p = Start-Process -FilePath $testsExe -ArgumentList '--selftest' -Wait -PassThru
$code = $p.ExitCode
Write-Host "selftest exit=$code"
if ($code -ne 0) { exit $code }

Write-Host "`n== diag-perf ==" -ForegroundColor Cyan
$p = Start-Process -FilePath $testsExe -ArgumentList '--diag-perf' -Wait -PassThru
$code = $p.ExitCode
Write-Host "perf diag exit=$code"
if ($code -ne 0) { exit $code }

Write-Host "`n== diag-round3 ==" -ForegroundColor Cyan
$p = Start-Process -FilePath $testsExe -ArgumentList '--diag-round3' -Wait -PassThru
$code = $p.ExitCode
Write-Host "diag exit=$code"
if ($code -ne 0) { exit $code }

Write-Host "`n== diag-round4 ==" -ForegroundColor Cyan
$p = Start-Process -FilePath $testsExe -ArgumentList '--diag-round4' -Wait -PassThru
$code = $p.ExitCode
Write-Host "diag exit=$code"
if ($code -ne 0) { exit $code }

if ($Ui) {
    Write-Host "`n== ui tree/flat selection ==" -ForegroundColor Cyan
    & (Join-Path $PSScriptRoot 'test-tree-flat-selection.ps1') -Exe $exe
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

    Write-Host "`n== ui context menu ==" -ForegroundColor Cyan
    & (Join-Path $PSScriptRoot 'test-context-menu.ps1') -Exe $exe
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

    Write-Host "`n== ui network view ==" -ForegroundColor Cyan
    & (Join-Path $PSScriptRoot 'test-network-view.ps1') -Exe $exe
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

    Write-Host "`n== ui performance/settings ==" -ForegroundColor Cyan
    & (Join-Path $PSScriptRoot 'test-performance-settings.ps1') -Exe $exe
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

    # The search diagnostics open a real window, so they stay behind -Ui.
    foreach ($searchDiag in @('--diag-search', '--diag-search-restore', '--diag-search-empty')) {
        Write-Host "`n== $searchDiag ==" -ForegroundColor Cyan
        $p = Start-Process -FilePath $exe -ArgumentList $searchDiag -Wait -PassThru
        $code = $p.ExitCode
        Write-Host "$searchDiag exit=$code"
        if ($code -ne 0) { exit $code }
    }
}

if ($StartupRuns -gt 0) {
    Write-Host "`n== startup x$StartupRuns ==" -ForegroundColor Cyan
    $log = Join-Path $env:TEMP 'TaskMgrLite\run.log'

    for ($i = 1; $i -le $StartupRuns; $i++) {
        Remove-Item $log -ErrorAction SilentlyContinue
        Start-Process -FilePath $exe -ArgumentList '--probe-exit','--real' -Wait | Out-Null

        # A missing log or a missing sample used to end in == OK == anyway,
        # which hid a broken --probe-exit; fail instead so the gate means something.
        $m = $null
        if (Test-Path $log) {
            $m = Select-String $log -Pattern 'first-frame-ms=([0-9.]+)' -ErrorAction SilentlyContinue |
                 Select-Object -First 1
        }

        if ($m) {
            Write-Host ("startup {0}: {1:F0} ms" -f $i, [double]$m.Matches[0].Groups[1].Value)
        }
        else {
            Write-Warning "startup ${i}: no first-frame-ms in $log"
            exit 1
        }
    }
}

Write-Host "`n== OK ==" -ForegroundColor Green
