#Requires -Version 5.1
# Round 0 build: normal Release build, then self-contained ReadyToRun publish.
# Script is intentionally ASCII-only so Windows PowerShell 5.1 and pwsh behave identically.
param(
    # Composite R2R also precompiles WPF's own assemblies; costs ~19 MB of output
    # but measured -67.5 ms median startup. Use -NoComposite for the lean build.
    [switch]$NoComposite
)
$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $PSScriptRoot
$coreProj = Join-Path $root 'src\TaskMgrLite.Core\TaskMgrLite.Core.csproj'
$proj = Join-Path $root 'src\TaskMgrLite\TaskMgrLite.csproj'
$testsProj = Join-Path $root 'tests\TaskMgrLite.Tests\TaskMgrLite.Tests.csproj'
$out  = Join-Path $root 'publish'

Write-Host '== SDK ==' -ForegroundColor Cyan
dotnet --version
dotnet --list-sdks
dotnet --info | Select-String -Pattern 'RID:' | ForEach-Object { $_.Line }

Write-Host "`n== build core (Release) ==" -ForegroundColor Cyan
dotnet build $coreProj -c Release -v minimal
if ($LASTEXITCODE -ne 0) { throw 'core build failed' }

Write-Host "`n== build (Release) ==" -ForegroundColor Cyan
dotnet build $proj -c Release -v minimal
if ($LASTEXITCODE -ne 0) { throw 'build failed' }

Write-Host "`n== publish (win-x64, self-contained, R2R) ==" -ForegroundColor Cyan
# Clean first: dotnet publish does not delete stale files from an old output dir.
if (Test-Path $out) { Remove-Item $out -Recurse -Force }
New-Item -ItemType Directory -Force -Path $out | Out-Null

# No PublishSingleFile: single-file extraction on first run adds 1-2s to cold start.
# PublishReadyToRunComposite precompiles the WPF framework assemblies too, not just
# this app: measured -67.5 ms median startup (60 paired runs, 95% CI -132..-29 ms)
# at the cost of ~19 MB of extra output. Set -NoComposite for the smaller build.
$r2rComposite = if ($NoComposite) { 'false' } else { 'true' }
dotnet publish $proj -c Release -r win-x64 --self-contained true `
    -p:PublishReadyToRun=true `
    -p:PublishReadyToRunComposite=$r2rComposite `
    -p:PublishSingleFile=false `
    -p:PublishTrimmed=false `
    -p:DebugType=None `
    -p:DebugSymbols=false `
    -p:GenerateDocumentationFile=false `
    -o $out -v minimal
if ($LASTEXITCODE -ne 0) { throw 'publish failed' }

Write-Host "`n== build tests (Release) ==" -ForegroundColor Cyan
# Tests/diagnostics never go into publish; built locally and in CI only.
dotnet build $testsProj -c Release -v minimal
if ($LASTEXITCODE -ne 0) { throw 'tests build failed' }

$exe = Join-Path $out 'TaskMgrLite.exe'
$size = (Get-ChildItem $out -Recurse -File | Measure-Object Length -Sum).Sum

Write-Host "`n== done ==" -ForegroundColor Green
Write-Host "exe : $exe"
Write-Host ("size: {0:N1} MB" -f ($size / 1MB))
