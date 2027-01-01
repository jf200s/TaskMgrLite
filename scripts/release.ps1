#Requires -Version 5.1
# Build clean self-contained and framework-dependent release packages.
# ASCII-only on purpose.
param(
    [string]$Version,
    [switch]$SkipTests,
    [switch]$Ui,
    [switch]$AllowDirty
)

$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $PSScriptRoot
$proj = Join-Path $root 'src\TaskMgrLite\TaskMgrLite.csproj'
$testsProj = Join-Path $root 'tests\TaskMgrLite.Tests\TaskMgrLite.Tests.csproj'
$testsExe = Join-Path $root 'tests\TaskMgrLite.Tests\bin\Release\net11.0-windows\TaskMgrLite.Tests.exe'
$dist = Join-Path $root 'dist'
$selfStage = Join-Path $dist 'TaskMgrLite-win-x64'
$frameworkStage = Join-Path $dist 'TaskMgrLite-win-x64-framework-dependent'
$readme = Join-Path $root 'README.md'

# Single source of truth for the version is <Version> in the csproj. The release
# workflow passes the tag with the leading v stripped, so this check also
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

$safeVersion = $Version -replace '[^0-9A-Za-z._-]', '-'
$untestedSuffix = if ($SkipTests) { '-untested' } else { '' }
$selfZip = Join-Path $dist ("TaskMgrLite-win-x64-{0}{1}.zip" -f $safeVersion, $untestedSuffix)
$frameworkZip = Join-Path $dist ("TaskMgrLite-win-x64-framework-dependent-{0}{1}.zip" -f $safeVersion, $untestedSuffix)

if (-not (Test-Path $readme)) { throw "missing README.md: $readme" }

Write-Host '== clean staging ==' -ForegroundColor Cyan
foreach ($path in @($selfStage, $frameworkStage)) {
    if (Test-Path $path) { Remove-Item $path -Recurse -Force }
    New-Item -ItemType Directory -Force -Path $path | Out-Null
}
foreach ($path in @($selfZip, "$selfZip.sha256", $frameworkZip, "$frameworkZip.sha256")) {
    if (Test-Path $path) { Remove-Item $path -Force }
}

function Invoke-Publish(
    [string]$Stage,
    [string]$Label,
    [bool]$SelfContained,
    [bool]$ReadyToRun,
    [bool]$ReadyToRunComposite = $false
) {
    $selfContainedValue = if ($SelfContained) { 'true' } else { 'false' }
    $readyToRunValue = if ($ReadyToRun) { 'true' } else { 'false' }
    $compositeValue = if ($ReadyToRunComposite) { 'true' } else { 'false' }

    Write-Host "`n== publish ($Label) ==" -ForegroundColor Cyan
    dotnet publish $proj -c Release -r win-x64 --self-contained $selfContainedValue `
        "-p:PublishReadyToRun=$readyToRunValue" `
        "-p:PublishReadyToRunComposite=$compositeValue" `
        -p:PublishSingleFile=false `
        -p:PublishTrimmed=false `
        -p:DebugType=None `
        -p:DebugSymbols=false `
        -p:GenerateDocumentationFile=false `
        -o $Stage -v minimal
    if ($LASTEXITCODE -ne 0) { throw "$Label publish failed" }
}

# Composite R2R keeps the self-contained package in step with build.ps1: it
# precompiles WPF's assemblies too, worth -67.5 ms median startup for +18.9 MB.
Invoke-Publish $selfStage 'win-x64, self-contained, ReadyToRun (composite)' $true $true $true
Invoke-Publish $frameworkStage 'win-x64, framework-dependent' $false $false

$selfExe = Join-Path $selfStage 'TaskMgrLite.exe'
$frameworkExe = Join-Path $frameworkStage 'TaskMgrLite.exe'
foreach ($exe in @($selfExe, $frameworkExe)) {
    if (-not (Test-Path $exe)) { throw "missing exe: $exe" }
}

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
    Write-Host "`n!! -SkipTests: selftest/diag/UI skipped; zips get a -untested suffix, not release candidates !!" -ForegroundColor Yellow
}

if ($Ui) {
    if ($SkipTests) { throw '-Ui cannot be combined with -SkipTests' }

    Write-Host "`n== ui: tree/flat selection ==" -ForegroundColor Cyan
    $selectionTest = Join-Path $PSScriptRoot 'test-tree-flat-selection.ps1'
    if (-not (Test-Path $selectionTest)) { throw "missing UI test: $selectionTest" }
    & $selectionTest -Exe $selfExe
    if ($LASTEXITCODE -ne 0) { throw 'tree/flat selection UI test failed' }

    Write-Host "`n== ui: context menu ==" -ForegroundColor Cyan
    $menuTest = Join-Path $PSScriptRoot 'test-context-menu.ps1'
    if (-not (Test-Path $menuTest)) { throw "missing UI test: $menuTest" }
    & $menuTest -Exe $selfExe
    if ($LASTEXITCODE -ne 0) { throw 'context menu UI test failed' }

    Write-Host "`n== ui: network view ==" -ForegroundColor Cyan
    $networkTest = Join-Path $PSScriptRoot 'test-network-view.ps1'
    if (-not (Test-Path $networkTest)) { throw "missing UI test: $networkTest" }
    & $networkTest -Exe $selfExe
    if ($LASTEXITCODE -ne 0) { throw 'network view UI test failed' }

    Write-Host "`n== ui: performance/settings ==" -ForegroundColor Cyan
    $perfTest = Join-Path $PSScriptRoot 'test-performance-settings.ps1'
    if (-not (Test-Path $perfTest)) { throw "missing UI test: $perfTest" }
    & $perfTest -Exe $selfExe
    if ($LASTEXITCODE -ne 0) { throw 'performance/settings UI test failed' }

    foreach ($searchDiag in @('--diag-search', '--diag-search-restore', '--diag-search-empty')) {
        Write-Host "`n== $searchDiag ==" -ForegroundColor Cyan
        $p = Start-Process -FilePath $selfExe -ArgumentList $searchDiag -Wait -PassThru
        Write-Host "$searchDiag exit=$($p.ExitCode)"
        if ($p.ExitCode -ne 0) { throw "$searchDiag failed" }
    }
}

function Finalize-Package(
    [string]$Stage,
    [string]$Zip,
    [string]$PackageLabel,
    [bool]$IncludeRuntimeNotices
) {
    Write-Host "`n== finalize $PackageLabel ==" -ForegroundColor Cyan

    # Defensive cleanup: release packages must not contain logs or symbols.
    Get-ChildItem -Path $Stage -Recurse -File -Force -Include *.pdb,*.xml,*.log,*.iobj,*.ipdb,*.lib,*.exp |
        Remove-Item -Force
    $logs = Join-Path $Stage 'logs'
    if (Test-Path $logs) { Remove-Item $logs -Recurse -Force }

    $versionText = "TaskMgrLite {0}`r`nPackage: {1}" -f $Version, $PackageLabel
    if ($SkipTests) { $versionText += "`r`nUntested build: tests and diagnostics were skipped" }
    $versionText | Set-Content -Path (Join-Path $Stage 'VERSION.txt') -Encoding ASCII

    $packageReadme = Join-Path $Stage 'README.md'
    Copy-Item $readme $packageReadme -Force
    Copy-Item (Join-Path $root 'LICENSE') (Join-Path $Stage 'LICENSE') -Force

    if (-not $IncludeRuntimeNotices) {
        # The runtime-notice paragraph is two lines: the first mentions .NET and
        # the second mentions ThirdPartyNotices.txt. Match it with ASCII anchors
        # so this script stays ASCII-only and works under Windows PowerShell 5.1.
        $readmeText = [System.IO.File]::ReadAllText($packageReadme)
        $nl = if ($readmeText.Contains("`r`n")) { "`r`n" } else { "`n" }
        $noticePattern = '(?ms)\r?\n[^\r\n]*\.NET[^\r\n]*\r?\n[^\r\n]*`ThirdPartyNotices\.txt`[^\r\n]*\r?\n?'
        $readmeText = [regex]::Replace($readmeText, $noticePattern, $nl)
        $readmeText = $readmeText.TrimEnd([char[]]"`r`n") +
            $nl + $nl +
            'Framework-dependent package requirement' + $nl +
            'Install the matching .NET 11 Windows Desktop Runtime for win-x64 before running TaskMgrLite.exe.' + $nl +
            'This package does not include the .NET runtime.' + $nl
        $utf8NoBom = New-Object System.Text.UTF8Encoding($false)
        [System.IO.File]::WriteAllText($packageReadme, $readmeText, $utf8NoBom)
    }

    $docs = Join-Path $root 'docs'
    if (Test-Path $docs) {
        $publicDocs = Join-Path $Stage 'docs'
        New-Item -ItemType Directory -Force -Path $publicDocs | Out-Null
        Copy-Item (Join-Path $docs '*.png') $publicDocs -Force
    }

    if ($IncludeRuntimeNotices) {
        Write-Host '== add dotnet notices ==' -ForegroundColor Cyan
        $dotnetRoot = Split-Path -Parent (Get-Command dotnet).Source
        foreach ($name in @('LICENSE.txt', 'ThirdPartyNotices.txt')) {
            $src = Join-Path $dotnetRoot $name
            if (-not (Test-Path $src)) { throw "missing runtime notice: $src" }
            Copy-Item $src (Join-Path $Stage $name) -Force
        }
    }

    Write-Host "== zip $PackageLabel ==" -ForegroundColor Cyan
    Compress-Archive -Path (Join-Path $Stage '*') -DestinationPath $Zip -CompressionLevel Optimal -Force
    $hash = (Get-FileHash $Zip -Algorithm SHA256).Hash
    "$hash  $([System.IO.Path]::GetFileName($Zip))" |
        Set-Content -Path "$Zip.sha256" -Encoding ASCII

    $files = Get-ChildItem $Stage -Recurse -File
    $sizeMb = ($files | Measure-Object Length -Sum).Sum / 1MB
    Write-Host ("zip MB : {0:N1}" -f ((Get-Item $Zip).Length / 1MB))
    Write-Host ("files  : {0} ({1:N1} MB unpacked)" -f $files.Count, $sizeMb)
    Write-Host "sha256 : $hash"

    [pscustomobject]@{
        Zip = $Zip
        Sha = "$Zip.sha256"
        Hash = $hash
        FileCount = $files.Count
        UnpackedMb = $sizeMb
    }
}

$selfResult = Finalize-Package $selfStage $selfZip 'self-contained ReadyToRun' $true
$frameworkResult = Finalize-Package $frameworkStage $frameworkZip 'framework-dependent' $false

Write-Host "`n== done ==" -ForegroundColor Green
Write-Host "version: $Version"
Write-Host "self-contained zip: $($selfResult.Zip)"
Write-Host "framework-dependent zip: $($frameworkResult.Zip)"
Write-Host 'startup measurement: scripts\measure-startup.ps1 -Exe <package>\TaskMgrLite.exe'
