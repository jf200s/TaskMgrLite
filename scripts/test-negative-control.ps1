#Requires -Version 5.1
# Negative control for the zero-dependency selftest suite: temporarily inject
# small, deterministic bugs into Core production sources, rebuild, and require
# the expected test failure. Build failures never count as caught mutations.
# Sources are restored byte-for-byte in finally blocks (never via git checkout).
# ASCII-only on purpose.
param(
    [string]$Configuration = 'Release',
    [string]$Filter = '',
    [string]$OutDir = ''
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$utf8 = New-Object System.Text.UTF8Encoding($false)
$testsProject = Join-Path $root 'tests\TaskMgrLite.Tests\TaskMgrLite.Tests.csproj'
$testsExe = Join-Path $root ("tests\TaskMgrLite.Tests\bin\{0}\net11.0-windows\TaskMgrLite.Tests.exe" -f $Configuration)
$selfTestRegistry = Join-Path $root 'tests\TaskMgrLite.Tests\SelfTest.cs'
$stopwatch = [System.Diagnostics.Stopwatch]::StartNew()

if ([string]::IsNullOrWhiteSpace($OutDir)) {
    $stamp = (Get-Date -Format 'yyyyMMdd-HHmmss') + '-' + $PID
    $OutDir = Join-Path $env:TEMP ("TaskMgrLite\negative-control\$stamp")
}
if (-not (Test-Path -LiteralPath $OutDir)) {
    New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
}
$OutDir = (Resolve-Path -LiteralPath $OutDir).Path
Write-Host "negative control logs: $OutDir"

function Write-Utf8NoBom([string]$Path, [string]$Text) {
    [System.IO.File]::WriteAllText($Path, $Text, $utf8)
}

function Get-BytesSha256([byte[]]$Bytes) {
    $sha = [System.Security.Cryptography.SHA256]::Create()
    try { return ([System.BitConverter]::ToString($sha.ComputeHash($Bytes))).Replace('-', '') }
    finally { $sha.Dispose() }
}

function Get-FileSha256([string]$Path) {
    return (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToUpperInvariant()
}

function Invoke-Captured([string]$FilePath, [string]$Arguments) {
    $psi = New-Object System.Diagnostics.ProcessStartInfo
    $psi.FileName = $FilePath
    $psi.Arguments = $Arguments
    $psi.WorkingDirectory = $root
    $psi.UseShellExecute = $false
    $psi.CreateNoWindow = $true
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError = $true
    $proc = New-Object System.Diagnostics.Process
    $proc.StartInfo = $psi
    try {
        [void]$proc.Start()
        $outTask = $proc.StandardOutput.ReadToEndAsync()
        $errTask = $proc.StandardError.ReadToEndAsync()
        $proc.WaitForExit()
        $combined = $outTask.Result + "`n" + $errTask.Result
        return [pscustomobject]@{ ExitCode = $proc.ExitCode; Output = $combined }
    }
    finally { $proc.Dispose() }
}

$dotnet = (Get-Command dotnet -ErrorAction Stop).Source
$buildArgs = 'build "{0}" -c "{1}" --nologo -v minimal' -f $testsProject, $Configuration

function Invoke-Build([bool]$NoIncremental) {
    $args = $buildArgs
    if ($NoIncremental) { $args += ' --no-incremental' }
    return (Invoke-Captured $dotnet $args)
}

function Invoke-SelfTest {
    return (Invoke-Captured $testsExe '--selftest')
}

function Get-MutatedFailureCount([string]$Output) {
    $m = [regex]::Match($Output, '\[test\] (\d+) passed, (\d+) failed')
    if ($m.Success) { return [int]$m.Groups[2].Value }
    return -1
}

function Get-FailedTestNames([string]$Output) {
    $names = @()
    foreach ($m in [regex]::Matches($Output, '\[test\] FAIL  ([^:\r\n]+):')) {
        $names += $m.Groups[1].Value
    }
    return ($names -join '; ')
}

# Name, TargetFile (repo-relative), OldText (must appear once), NewText, ExpectedTestName.
$allCases = @(
    [pscustomobject]@{
        Name = 'process-name-odd-length'
        TargetFile = 'src/TaskMgrLite.Core/ProcessEnumerator.cs'
        OldText = 'if ((nameByteLength & 1) != 0)'
        NewText = 'if (nameByteLength < 0)'
        ExpectedTestName = 'parse into validates bounds'
    },
    [pscustomobject]@{
        Name = 'process-next-offset-header-floor'
        TargetFile = 'src/TaskMgrLite.Core/ProcessEnumerator.cs'
        OldText = '(nextOffset < HeaderSize || (nextOffset & 7) != 0 || nextOffset > writtenLength - offset)'
        NewText = '(nextOffset < 1 || (nextOffset & 7) != 0 || nextOffset > writtenLength - offset)'
        ExpectedTestName = 'parse into validates bounds'
    },
    [pscustomobject]@{
        Name = 'command-line-odd-byte-length'
        TargetFile = 'src/TaskMgrLite.Core/CommandLineReader.cs'
        OldText = 'if (textPointer == 0 || (byteLength & 1) != 0)'
        NewText = 'if (textPointer == 0)'
        ExpectedTestName = 'command line unicode string parser'
    },
    [pscustomobject]@{
        Name = 'collector-accepts-null-snapshot'
        TargetFile = 'src/TaskMgrLite.Core/ProcessCollector.cs'
        OldText = "        if (snapshot is null)`n            return false;"
        NewText = "        if (snapshot is null)`n            return true;"
        ExpectedTestName = 'failed sample keeps last snapshot'
    },
    [pscustomobject]@{
        Name = 'port-owner-ignores-create-time'
        TargetFile = 'src/TaskMgrLite.Core/PortOwnerIdentity.cs'
        OldText = 'if (liveCreateTime != known.CreateTime)'
        NewText = 'if (liveCreateTime != liveCreateTime)'
        ExpectedTestName = 'port owner identity rejects reused pid'
    },
    [pscustomobject]@{
        Name = 'metrics-session-publishes-after-stop'
        TargetFile = 'src/TaskMgrLite.Core/MetricsSession.cs'
        OldText = 'if (_stop.IsSet)'
        NewText = 'if (_stop.IsSet && _tickMs < 0)'
        ExpectedTestName = 'metrics session stop is non-blocking'
    },
    [pscustomobject]@{
        Name = 'kill-guard-mislabels-system'
        TargetFile = 'src/TaskMgrLite.Core/ProcessTerminator.cs'
        OldText = 'KillStatus.SystemProcess, 0'
        NewText = 'KillStatus.AccessDenied, 0'
        ExpectedTestName = 'kill guards block system and self'
    },
    [pscustomobject]@{
        Name = 'tree-kill-plan-not-reversed'
        TargetFile = 'src/TaskMgrLite.Core/TreeFlattener.cs'
        OldText = 'output.Reverse();'
        NewText = '// post-order reverse disabled'
        ExpectedTestName = 'tree kill plan is post-order'
    },
    [pscustomobject]@{
        Name = 'file-description-ignores-create-time'
        TargetFile = 'src/TaskMgrLite.Core/FileDescriptionReader.cs'
        OldText = 'if (key.CreateTime != 0 && createTime != key.CreateTime)'
        NewText = 'if (key.CreateTime != 0 && createTime != createTime)'
        ExpectedTestName = 'file description cache guards identity and access'
    },
    [pscustomobject]@{
        Name = 'se-debug-non-admin-retries'
        TargetFile = 'src/TaskMgrLite.Core/SeDebugProcessOpener.cs'
        OldText = 'if (!_isAdminToken())'
        NewText = 'if (_isAdminToken())'
        ExpectedTestName = 'debug privilege non admin skips retry'
    },
    [pscustomobject]@{
        Name = 'toggle-expanded-inverts-target'
        TargetFile = 'src/TaskMgrLite/ViewModels/MainViewModel.cs'
        OldText = 'SetExpanded(row, expand: _visibility.Collapsed.Contains(key));'
        NewText = 'SetExpanded(row, expand: !_visibility.Collapsed.Contains(key));'
        ExpectedTestName = 'vm toggle expanded collapses and expands'
    }
)

$cases = @($allCases | Where-Object { [string]::IsNullOrWhiteSpace($Filter) -or $_.Name -match $Filter })
if ($cases.Count -eq 0) { throw "Filter '$Filter' matched 0 negative control cases." }

# Snapshot git status and every target file's original bytes + SHA256 up front.
$gitStatusBefore = ((& git -C $root status --porcelain) -join "`n")
$registryText = [System.IO.File]::ReadAllText($selfTestRegistry, [System.Text.Encoding]::UTF8)

$fileStates = @{}
foreach ($case in $cases) {
    $case | Add-Member -NotePropertyName ExpectedPattern -NotePropertyValue (
        '\[test\] FAIL  ' + [regex]::Escape($case.ExpectedTestName) + ':') -Force

    if (-not $fileStates.ContainsKey($case.TargetFile)) {
        $full = Join-Path $root $case.TargetFile
        $bytes = [System.IO.File]::ReadAllBytes($full)
        $fileStates[$case.TargetFile] = [pscustomobject]@{
            FullPath = $full
            Bytes    = $bytes
            Sha256   = Get-BytesSha256 $bytes
        }
    }

    # Preflight anchor uniqueness, encoding round-trip, and registered test name.
    $state = $fileStates[$case.TargetFile]
    $text = [System.Text.Encoding]::UTF8.GetString($state.Bytes)
    $count = [regex]::Matches($text, [regex]::Escape($case.OldText)).Count
    if ($count -ne 1) { throw "Config error in '$($case.Name)': OldText occurs $count times in $($case.TargetFile)." }
    if ($utf8.GetBytes($text).Length -ne $state.Bytes.Length) {
        throw "Config error: $($case.TargetFile) is not clean BOM-less UTF-8."
    }
    if ($case.NewText -eq $case.OldText) { throw "Config error in '$($case.Name)': NewText equals OldText." }
    if (-not $registryText.Contains('"' + $case.ExpectedTestName + '"')) {
        throw "Config error in '$($case.Name)': test '$($case.ExpectedTestName)' not found in SelfTest.cs."
    }
}

$results = New-Object System.Collections.ArrayList
$baselineExitCode = $null
$recoveryExitCode = $null
$baselinePassed = $false
$recoveryPassed = $false
$hashesMatch = $false
$gitStatusUnchanged = $false
$overallExitCode = 1

try {
    # Global baseline: clean build + green selftest before injecting anything.
    $clean = Invoke-Captured $dotnet ('clean "{0}" -c "{1}" --nologo -v minimal' -f $testsProject, $Configuration)
    Write-Utf8NoBom (Join-Path $OutDir 'baseline.clean.log') $clean.Output
    if ($clean.ExitCode -ne 0) { throw "Baseline dotnet clean failed (exit $($clean.ExitCode))." }

    $baseBuild = Invoke-Build $false
    Write-Utf8NoBom (Join-Path $OutDir 'baseline.build.log') $baseBuild.Output
    if ($baseBuild.ExitCode -ne 0) { throw "Baseline build failed (exit $($baseBuild.ExitCode)); aborting before mutations." }

    $baseTest = Invoke-SelfTest
    $baselineExitCode = $baseTest.ExitCode
    Write-Utf8NoBom (Join-Path $OutDir 'baseline.selftest.log') $baseTest.Output
    $baselinePassed = ($baseTest.ExitCode -eq 0)
    if (-not $baselinePassed) { throw "Baseline selftest failed (exit $($baseTest.ExitCode)); aborting before mutations." }
    Write-Host ("baseline OK: build exit=0, selftest exit=0 ({0})" -f ($OutDir))

    foreach ($case in $cases) {
        $state = $fileStates[$case.TargetFile]
        $caseLog = Join-Path $OutDir ($case.Name + '.mutated.log')
        $buildLog = Join-Path $OutDir ($case.Name + '.build.log')
        $summary = [ordered]@{
            Name               = $case.Name
            TargetFile         = $case.TargetFile
            ExpectedTestName   = $case.ExpectedTestName
            ExpectedPattern    = $case.ExpectedPattern
            Status             = 'NotRun'
            BuildExitCode      = $null
            MutatedExitCode    = $null
            MutatedFailedCount = -1
            PatternMatched     = $false
            FailedTests        = ''
            RestoredShaMatch   = $false
            Passed             = $false
            BuildLog           = $buildLog
            MutatedLog         = $caseLog
        }

        if ((Get-FileSha256 $state.FullPath) -ne $state.Sha256) {
            throw "Refusing to mutate $($case.TargetFile): SHA256 differs from script baseline."
        }

        try {
            $originalText = [System.Text.Encoding]::UTF8.GetString($state.Bytes)
            $mutatedText = $originalText.Replace($case.OldText, $case.NewText)
            $mutatedBytes = $utf8.GetBytes($mutatedText)
            if ((Get-BytesSha256 $mutatedBytes) -eq $state.Sha256) {
                throw "Mutation '$($case.Name)' produced identical bytes."
            }
            [System.IO.File]::WriteAllBytes($state.FullPath, $mutatedBytes)

            $build = Invoke-Build $false
            $summary.BuildExitCode = $build.ExitCode
            Write-Utf8NoBom $buildLog $build.Output

            if ($build.ExitCode -ne 0) {
                # Never run a stale exe after a failed build.
                $summary.Status = 'BuildFailed'
            }
            else {
                $mut = Invoke-SelfTest
                $summary.MutatedExitCode = $mut.ExitCode
                $summary.MutatedFailedCount = Get-MutatedFailureCount $mut.Output
                $summary.PatternMatched = ($mut.Output -match $case.ExpectedPattern)
                $summary.FailedTests = Get-FailedTestNames $mut.Output
                Write-Utf8NoBom $caseLog $mut.Output

                if ($mut.ExitCode -eq 0) { $summary.Status = 'MutatedStayedGreen' }
                elseif (-not $summary.PatternMatched) { $summary.Status = 'PatternNotMatched' }
                else { $summary.Status = 'CaughtAsExpected' }
            }
        }
        finally {
            [System.IO.File]::WriteAllBytes($state.FullPath, $state.Bytes)
            $restoredSha = Get-FileSha256 $state.FullPath
            $summary.RestoredShaMatch = ($restoredSha -eq $state.Sha256)
            if (-not $summary.RestoredShaMatch) {
                throw "CRITICAL: failed to restore original bytes of $($case.TargetFile); stopping all cases."
            }
        }

        $summary.Passed = ($summary.Status -eq 'CaughtAsExpected' -and $summary.RestoredShaMatch)
        [void]$results.Add([pscustomobject]$summary)
        $tag = if ($summary.Passed) { 'PASS' } else { 'FAIL' }
        $color = if ($summary.Passed) { 'Green' } else { 'Red' }
        Write-Host ("{0} {1}: expected='{2}' mutatedFailed={3} exit={4} status={5}" -f `
            $tag, $case.Name, $case.ExpectedTestName, $summary.MutatedFailedCount, `
            $summary.MutatedExitCode, $summary.Status) -ForegroundColor $color
    }
}
catch {
    Write-Host "negative control error: $($_.Exception.Message)" -ForegroundColor Red
}
finally {
    # Global restore verification: byte-exact sources, clean rebuild, green selftest, git status unchanged.
    foreach ($key in $fileStates.Keys) {
        $s = $fileStates[$key]
        if ((Get-FileSha256 $s.FullPath) -ne $s.Sha256) {
            [System.IO.File]::WriteAllBytes($s.FullPath, $s.Bytes)
        }
    }
    $hashesMatch = $true
    foreach ($key in $fileStates.Keys) {
        if ((Get-FileSha256 $fileStates[$key].FullPath) -ne $fileStates[$key].Sha256) { $hashesMatch = $false }
    }

    if ($hashesMatch -and (Test-Path -LiteralPath $testsExe)) {
        $recBuild = Invoke-Build $true
        Write-Utf8NoBom (Join-Path $OutDir 'recovery.build.log') $recBuild.Output
        if ($recBuild.ExitCode -eq 0) {
            $recTest = Invoke-SelfTest
            $recoveryExitCode = $recTest.ExitCode
            Write-Utf8NoBom (Join-Path $OutDir 'recovery.selftest.log') $recTest.Output
            $recoveryPassed = ($recTest.ExitCode -eq 0)
        }
    }

    $gitStatusAfter = ((& git -C $root status --porcelain) -join "`n")
    $gitStatusUnchanged = ($gitStatusAfter -ceq $gitStatusBefore)
    $passedCount = @($results | Where-Object { $_.Passed }).Count
    $totalCount = $cases.Count
    if ($passedCount -eq $totalCount -and $totalCount -gt 0 -and $baselinePassed -and `
        $recoveryPassed -and $hashesMatch -and $gitStatusUnchanged) {
        $overallExitCode = 0
    }

    $stopwatch.Stop()
    $summaryDoc = [ordered]@{
        Configuration     = $Configuration
        Filter            = $Filter
        StartedLocal      = (Get-Date).ToString('o')
        DurationSeconds   = [math]::Round($stopwatch.Elapsed.TotalSeconds, 2)
        OutDir            = $OutDir
        BaselineExitCode  = $baselineExitCode
        BaselinePassed    = $baselinePassed
        RecoveryExitCode  = $recoveryExitCode
        RecoveryPassed    = $recoveryPassed
        AllHashesMatch    = $hashesMatch
        GitStatusUnchanged = $gitStatusUnchanged
        PassedCases       = $passedCount
        TotalCases        = $totalCount
        OverallPassed     = ($overallExitCode -eq 0)
        Cases             = $results.ToArray()
    }
    $summaryPath = Join-Path $OutDir 'summary.json'
    Write-Utf8NoBom $summaryPath ($summaryDoc | ConvertTo-Json -Depth 6)

    Write-Host "restored: hashesMatch=$hashesMatch recoveryExit=$recoveryExitCode gitStatusUnchanged=$gitStatusUnchanged"
    Write-Host ("negative control: {0}/{1} passed ({2:N1}s)" -f $passedCount, $totalCount, $stopwatch.Elapsed.TotalSeconds)
    Write-Host "summary json: $summaryPath"
}

exit $overallExitCode
