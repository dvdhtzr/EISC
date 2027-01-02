<#
.SYNOPSIS
Runs every check in .github/workflows/ci.yml on this computer.

.DESCRIPTION
Runs the .NET Release build, unit tests, M1 mutation gate, integration tests
and web build against the current checkout, then prints a summary. Later checks
still run when an earlier one fails, except that .NET tests need the .NET build.
Exits with code 1 if any check fails.

The mutation gate only accepts a clean commit, so commit first or pass
-SkipMutation while you are still editing. Stop any EISC process started from
this checkout before running, because Windows locks files that are in use.

Keep these steps in line with .github/workflows/ci.yml, which can still be
started by hand from the Actions tab on GitHub.

.PARAMETER SkipMutation
Leaves out the mutation gate, which is the slowest check. The summary marks it
as skipped, so such a run is not a full pass.

.PARAMETER ResultsDirectory
Where test results and mutation evidence are written. Must not exist yet.
Defaults to a new folder under %LOCALAPPDATA%\EISC-LocalCi.

.EXAMPLE
powershell -ExecutionPolicy Bypass -File tests\Invoke-LocalCi.ps1

.EXAMPLE
powershell -ExecutionPolicy Bypass -File tests\Invoke-LocalCi.ps1 -SkipMutation
#>
[CmdletBinding()]
param(
    [switch]$SkipMutation,
    [string]$ResultsDirectory
)

$ErrorActionPreference = 'Stop'

$Root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$Web = Join-Path $Root 'web'

$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE = 'true'
$env:DOTNET_NOLOGO = '1'

# npm.cmd avoids the npm.ps1 shim, which execution policy can block.
$Npm = if ($env:OS -eq 'Windows_NT') { 'npm.cmd' } else { 'npm' }

foreach ($Tool in @('git', 'dotnet', 'node', $Npm)) {
    if (-not (Get-Command $Tool -ErrorAction SilentlyContinue)) {
        throw "$Tool was not found on PATH."
    }
}

if ([string]::IsNullOrWhiteSpace($ResultsDirectory)) {
    $Parent = if ($env:LOCALAPPDATA) {
        $env:LOCALAPPDATA
    } else {
        [IO.Path]::GetTempPath()
    }

    $ResultsDirectory = Join-Path (Join-Path $Parent 'EISC-LocalCi') (
        (Get-Date -Format 'yyyyMMdd-HHmmss') +
        '-' + [guid]::NewGuid().ToString('N').Substring(0, 8)
    )
}

$ResultsDirectory = $ExecutionContext.SessionState.Path.
    GetUnresolvedProviderPathFromPSPath($ResultsDirectory)

if (Test-Path -LiteralPath $ResultsDirectory) {
    throw "Results directory already exists: $ResultsDirectory"
}

$Results = New-Object System.Collections.Generic.List[object]

function Invoke-Native {
    param([string]$Command, [string[]]$Arguments)

    & $Command @Arguments | Out-Host

    if ($LASTEXITCODE -ne 0) {
        throw "$Command $($Arguments -join ' ') failed with exit $LASTEXITCODE."
    }
}

function Invoke-Check {
    param([string]$Name, [string]$Directory, [scriptblock]$Action)

    Write-Host "`n=== $Name ===" -ForegroundColor Cyan
    $Timer = [Diagnostics.Stopwatch]::StartNew()
    $Result = 'PASS'
    Push-Location $Directory

    try {
        & $Action
    }
    catch {
        $Result = 'FAIL'
        Write-Host $_ -ForegroundColor Red
    }
    finally {
        Pop-Location
    }

    $Results.Add([pscustomobject]@{
        Check = $Name
        Result = $Result
        Minutes = [math]::Round($Timer.Elapsed.TotalMinutes, 1)
    })
}

function Skip-Check {
    param([string]$Name)

    $Results.Add([pscustomobject]@{
        Check = $Name
        Result = 'SKIPPED'
        Minutes = 0
    })
}

Push-Location $Root

try {
    $Commit = (& git rev-parse HEAD)

    if ($LASTEXITCODE -ne 0) {
        throw 'Cannot determine the current commit.'
    }

    $Dirty = @(& git status --porcelain)

    if ($LASTEXITCODE -ne 0) {
        throw 'Cannot read the working tree status.'
    }

    # Report this now rather than after several minutes of building and testing.
    if ($Dirty.Count -ne 0 -and -not $SkipMutation) {
        throw ('The mutation gate needs a clean commit. Commit your changes, ' +
            'or pass -SkipMutation.')
    }
}
finally {
    Pop-Location
}

$NodeVersion = & node --version

if ($NodeVersion -notlike 'v20.*') {
    Write-Warning "The GitHub workflow builds with Node 20; this is $NodeVersion."
}

[void][IO.Directory]::CreateDirectory($ResultsDirectory)
Write-Host "Commit: $Commit"
Write-Host "Results: $ResultsDirectory"

Invoke-Check 'Build .NET' $Root {
    Invoke-Native dotnet @('restore', 'src/EI.sln')
    Invoke-Native dotnet @('build', 'src/EI.sln', '-c', 'Release', '--no-restore')
}

if ($Results[0].Result -eq 'PASS') {
    Invoke-Check 'Unit tests' $Root {
        Invoke-Native dotnet @(
            'test', 'src/EI.Tests.Unit/EI.Tests.Unit.csproj', '-c', 'Release',
            '--logger', 'trx',
            '--results-directory', (Join-Path $ResultsDirectory 'unit'))
    }

    if ($SkipMutation) {
        Skip-Check 'Mutation gate'
    } else {
        Invoke-Check 'Mutation gate' $Root {
            & (Join-Path $PSScriptRoot 'mutation/Test-M1Mutation.ps1') `
                -EvidenceDirectory (Join-Path $ResultsDirectory 'mutation')
        }
    }

    Invoke-Check 'Integration tests' $Root {
        Invoke-Native dotnet @(
            'test', 'src/EI.Tests.Integration/EI.Tests.Integration.csproj',
            '-c', 'Release', '--logger', 'trx',
            '--results-directory', (Join-Path $ResultsDirectory 'integration'))
    }
} else {
    Skip-Check 'Unit tests'
    Skip-Check 'Mutation gate'
    Skip-Check 'Integration tests'
}

# Backup encryption needs no database: round trips, wrong keys, changed bytes and where the key may live.
Invoke-Check 'Backup encryption' $Root {
    $output = & powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'data/Test-EiscBackupEncryption.ps1')
    $output | Write-Host
    if ($LASTEXITCODE -ne 0 -or -not ($output -match '^M27_BACKUP_ENCRYPTION_PASS')) { throw 'The backup encryption test failed.' }
}

Invoke-Check 'Build web' $Web {
    Invoke-Native $Npm @('ci')
    Invoke-Native $Npm @('run', 'build')
}

# A fixed width keeps the table visible when output is redirected to a file.
$Results | Format-Table -AutoSize | Out-String -Width 100 | Write-Host
Write-Host "Results: $ResultsDirectory"

if (@($Results | Where-Object { $_.Result -eq 'FAIL' }).Count -ne 0) {
    Write-Host "LOCAL_CI_FAIL: $Commit" -ForegroundColor Red
    exit 1
}

if (@($Results | Where-Object { $_.Result -eq 'SKIPPED' }).Count -ne 0) {
    Write-Host "LOCAL_CI_PARTIAL_PASS: $Commit" -ForegroundColor Yellow
    exit 0
}

Write-Host "LOCAL_CI_PASS: $Commit" -ForegroundColor Green
exit 0
