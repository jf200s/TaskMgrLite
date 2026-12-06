#Requires -Version 5.1
# Clean, self-contained ReadyToRun release package.
# ASCII-only on purpose.
param(
    [string]$Version,
    [switch]$SkipTests,
    [switch]$Ui,
    [switch]$AllowDirty
)

$ErrorActionPreference = 'Stop'

$root  = Split-Path -Parent $PSScriptRoot
$proj  = Join-Path $root 'src\TaskMgrLite\TaskMgrLite.csproj'
$testsProj = Join-Path $root 'tests\TaskMgrLite.Tests\TaskMgrLite.Tests.csproj'
$testsExe  = Join-Path $root 'tests\TaskMgrLite.Tests\bin\Release\net11.0-windows\TaskMgrLite.Tests.exe'
$dist  = Join-Path $root 'dist'
$stage = Join-Path $dist 'TaskMgrLite-win-x64'
$readme = Join-Path $root 'README.md'

# Single source of truth for the version is <Version> in the csproj. The release
# workflow passes the tag with the leading "v" stripped, so this check also
# enforces tag == csproj, and it fails before any build work starts.
$csproj = [xml](Get-Content -Path $proj -Raw)
$versionNode = $csproj.SelectSingleNode('/Project/PropertyGroup/Version')
if (-not $versionNode -or -not $versionNode.InnerText.Trim()) {
    throw "csproj has no <Version>: $proj"
}
$projVersion = $versionNode.InnerText.Trim()
if ($Version) {
    if ($Version -ne $projVersion) {
        throw "version mismatch: -Version $Version but csproj has $projVersion"
    }
} else {
    $Version = $projVersion
}

# A release package must map to a commit: refuse to package a dirty work tree,
# because such a package matches no commit. -AllowDirty is an explicit escape
# hatch for local experiments only.
if (Test-Path (Join-Path $root '.git')) {
    $dirty = & git -C $root status --porcelain
    if ($LASTEXITCODE -ne 0) { throw 'git status failed' }
    if ($dirty) {
        if (-not $AllowDirty) {
            $dirty | ForEach-Object { Write-Host "  $_" }
            throw 'working tree is dirty; commit first, or pass -AllowDirty for local experiments'
        }
        Write-Host 'warning: working tree is dirty; -AllowDirty given, packaging uncommitted state' -ForegroundColor Yellow
    }
} else {
    Write-Host 'note: not a git work tree (source tarball?); clean-worktree gate skipped' -ForegroundColor Yellow
}

# An untested package must be impossible to mistake for a release: mark both the
# zip name and VERSION.txt.
$safeVersion = $Version -replace '[^0-9A-Za-z._-]', '-'
$untestedSuffix = if ($SkipTests) { '-untested' } else { '' }
$zip = Join-Path $dist ("TaskMgrLite-win-x64-{0}{1}.zip" -f $safeVersion, $untestedSuffix)

if (-not (Test-Path $readme)) { throw "missing README.md: $readme" }

Write-Host '== clean staging ==' -ForegroundColor Cyan
if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
if (Test-Path $zip) { Remove-Item $zip -Force }
New-Item -ItemType Directory -Force -Path $stage | Out-Null

Write-Host "`n== publish (win-x64, self-contained, R2R) ==" -ForegroundColor Cyan
dotnet publish $proj -c Release -r win-x64 --self-contained true `
    -p:PublishReadyToRun=true `
    -p:PublishSingleFile=false `
    -p:PublishTrimmed=false `
    -p:DebugType=None `
    -p:DebugSymbols=false `
    -p:GenerateDocumentationFile=false `
    -o $stage -v minimal
if ($LASTEXITCODE -ne 0) { throw 'publish failed' }

$exe = Join-Path $stage 'TaskMgrLite.exe'
if (-not (Test-Path $exe)) { throw "missing exe: $exe" }

# TaskMgrLite.Sensors (LHM wrapper) is a ProjectReference of the main exe, so a normal
# self-contained publish should carry LibreHardwareMonitorLib.dll along automatically.
# This is a tripwire, not a feature: if NuGet restore silently drops it, or a future
# flip to PublishSingleFile hides it inside the bundle, this catches it at release time
# instead of at a user's machine with a permanently blank CPU temperature reading.
$lhmDll = Join-Path $stage 'LibreHardwareMonitorLib.dll'
if (-not (Test-Path $lhmDll)) {
    throw "missing optional-sensor dependency: $lhmDll (check TaskMgrLite.Sensors project reference / NuGet restore)"
}

# LHM is MPL-2.0; append its notice to the runtime's ThirdPartyNotices.txt so the
# combined file ships with the package (the runtime copy is overwritten below,
# in the "add dotnet notices" step, so this append happens after that step runs
# — see the second occurrence of $thirdPartyNotices for the actual append).

if (-not $SkipTests) {
    Write-Host "`n== build tests ==" -ForegroundColor Cyan
    dotnet build $testsProj -c Release -v minimal
    if ($LASTEXITCODE -ne 0) { throw 'tests build failed' }
    if (-not (Test-Path $testsExe)) { throw "missing tests exe: $testsExe" }

    Write-Host "`n== selftest ==" -ForegroundColor Cyan
    $p = Start-Process -FilePath $testsExe -ArgumentList '--selftest' -Wait -PassThru
    Write-Host "selftest exit=$($p.ExitCode)"
    if ($p.ExitCode -ne 0) { throw 'selftest failed' }

    foreach ($diag in @('--diag-round3', '--diag-round4', '--diag-perf', '--diag-bench')) {
        Write-Host "`n== $diag ==" -ForegroundColor Cyan
        $p = Start-Process -FilePath $testsExe -ArgumentList $diag -Wait -PassThru
        Write-Host "$diag exit=$($p.ExitCode)"
        if ($p.ExitCode -ne 0) { throw "$diag failed" }
    }
} else {
    Write-Host "`n!! -SkipTests: selftest/diag/UI skipped; zip gets a -untested suffix, not a release candidate !!" -ForegroundColor Yellow
}

if ($Ui) {
    if ($SkipTests) { throw '-Ui cannot be combined with -SkipTests' }

    Write-Host "`n== ui: tree/flat selection ==" -ForegroundColor Cyan
    $selectionTest = Join-Path $PSScriptRoot 'test-tree-flat-selection.ps1'
    if (-not (Test-Path $selectionTest)) { throw "missing UI test: $selectionTest" }
    & $selectionTest -Exe $exe
    if ($LASTEXITCODE -ne 0) { throw 'tree/flat selection UI test failed' }

    Write-Host "`n== ui: context menu ==" -ForegroundColor Cyan
    $menuTest = Join-Path $PSScriptRoot 'test-context-menu.ps1'
    if (-not (Test-Path $menuTest)) { throw "missing UI test: $menuTest" }
    & $menuTest -Exe $exe
    if ($LASTEXITCODE -ne 0) { throw 'context menu UI test failed' }

    Write-Host "`n== ui: network view ==" -ForegroundColor Cyan
    $networkTest = Join-Path $PSScriptRoot 'test-network-view.ps1'
    if (-not (Test-Path $networkTest)) { throw "missing UI test: $networkTest" }
    & $networkTest -Exe $exe
    if ($LASTEXITCODE -ne 0) { throw 'network view UI test failed' }

    foreach ($searchDiag in @('--diag-search', '--diag-search-restore', '--diag-search-empty')) {
        Write-Host "`n== $searchDiag ==" -ForegroundColor Cyan
        $p = Start-Process -FilePath $exe -ArgumentList $searchDiag -Wait -PassThru
        Write-Host "$searchDiag exit=$($p.ExitCode)"
        if ($p.ExitCode -ne 0) { throw "$searchDiag failed" }
    }
}

Write-Host "`n== strip build artifacts ==" -ForegroundColor Cyan
# Defensive cleanup: the release package must not contain logs or symbols.
Get-ChildItem -Path $stage -Recurse -File -Force -Include *.pdb,*.xml,*.log,*.iobj,*.ipdb,*.lib,*.exp |
    Remove-Item -Force
$logs = Join-Path $stage 'logs'
if (Test-Path $logs) { Remove-Item $logs -Recurse -Force }

$versionText = "TaskMgrLite {0}" -f $Version
if ($SkipTests) { $versionText += ' (untested build: tests and diagnostics were skipped)' }
$versionText |
    Set-Content -Path (Join-Path $stage 'VERSION.txt') -Encoding ASCII

Write-Host "`n== add docs ==" -ForegroundColor Cyan
Copy-Item $readme (Join-Path $stage 'README.md') -Force
Copy-Item (Join-Path $root 'LICENSE') (Join-Path $stage 'LICENSE') -Force
$docs = Join-Path $root 'docs'
if (Test-Path $docs) {
    $publicDocs = Join-Path $stage 'docs'
    New-Item -ItemType Directory -Force -Path $publicDocs | Out-Null
    Copy-Item (Join-Path $docs '*.png') $publicDocs -Force
}

# The self-contained package carries the .NET runtime, so ship its license and
# third-party notices alongside.
Write-Host "`n== add dotnet notices ==" -ForegroundColor Cyan
$dotnetRoot = Split-Path -Parent (Get-Command dotnet).Source
foreach ($name in @('LICENSE.txt', 'ThirdPartyNotices.txt')) {
    $src = Join-Path $dotnetRoot $name
    if (-not (Test-Path $src)) { throw "missing runtime notice: $src" }
    Copy-Item $src (Join-Path $stage $name) -Force
    Write-Host "  $name"
}

# Append the LHM (MPL-2.0) notice to the staged ThirdPartyNotices.txt. This must run
# after the copy above, which would otherwise overwrite it on a re-run.
# Read/write explicitly as UTF-8 without BOM: the notice file is UTF-8 no-BOM, and
# PowerShell 5.1's Get-Content defaults to ANSI, which would double-encode Chinese text.
$sensorsNotice = Join-Path $root 'THIRD-PARTY-NOTICES-SENSORS.txt'
if (-not (Test-Path $sensorsNotice)) { throw "missing sensors notice: $sensorsNotice" }
$stagedNotices = Join-Path $stage 'ThirdPartyNotices.txt'
$sensorsText = Get-Content -Path $sensorsNotice -Raw -Encoding UTF8
$utf8NoBom = New-Object System.Text.UTF8Encoding($false)
[System.IO.File]::AppendAllText($stagedNotices, "`r`n`r`n" + $sensorsText, $utf8NoBom)
Write-Host "  ThirdPartyNotices.txt (+ CPU sensor module / LibreHardwareMonitorLib MPL-2.0 notice)"

Write-Host "`n== zip ==" -ForegroundColor Cyan
Compress-Archive -Path (Join-Path $stage '*') -DestinationPath $zip -CompressionLevel Optimal -Force
$hash = Get-FileHash $zip -Algorithm SHA256
$hashFile = "$zip.sha256"
"$($hash.Hash)  $([System.IO.Path]::GetFileName($zip))" |
    Set-Content -Path $hashFile -Encoding ASCII

$files = Get-ChildItem $stage -Recurse -File
$sizeMb = ($files | Measure-Object Length -Sum).Sum / 1MB

Write-Host "`n== done ==" -ForegroundColor Green
Write-Host "version: $Version"
Write-Host "folder : $stage"
Write-Host "exe    : $exe"
Write-Host "zip    : $zip"
Write-Host ("zip MB : {0:N1}" -f ((Get-Item $zip).Length / 1MB))
Write-Host ("files  : {0} ({1:N1} MB unpacked)" -f $files.Count, $sizeMb)
Write-Host "sha256 : $($hash.Hash)"
Write-Host "pdb/xml/log files in package:"
Get-ChildItem $stage -Recurse -File -Force -Include *.pdb,*.xml,*.log |
    Select-Object -ExpandProperty FullName
