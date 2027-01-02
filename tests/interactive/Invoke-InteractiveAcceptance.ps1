<#
.SYNOPSIS
Walks through EISC in a real browser as every kind of user (M16).

.DESCRIPTION
Part 1 signs in with passwords and authenticator codes as an administrator, two
coordinators, a supervisor, an evaluator and a biller. Part 2 uses Demo Mode
before a reset, after it, and after restoring the backup. Both parts fail on any
browser error that no step explains, any request outside this computer, and any
accessibility finding.

Creates its own eisc_accept_* and eisc_demo_accept_* databases and work folder,
and removes them afterwards. Sets the shared eisc_app password to
-RuntimePassword, as the other acceptance scripts do. Requires the .NET SDK,
Node.js and Microsoft Edge. AI stays off.

.PARAMETER BrowserPath
Uses this Chromium-based browser instead of the installed Microsoft Edge.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)] [string]$AdminPassword,
    [Parameter(Mandatory = $true)] [string]$RuntimePassword,
    [string]$PostgresBin,
    [string]$BrowserPath
)

$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$scripts = Join-Path (Join-Path $repo 'deploy') 'windows-native'
Import-Module (Join-Path $scripts 'EiscDatabase.psm1') -Force

$connection = New-EiscConnection $PostgresBin 'postgres' $AdminPassword
$suffix = [Guid]::NewGuid().ToString('N').Substring(0, 12)
$database = "eisc_accept_$suffix"
$demoDatabase = "eisc_demo_accept_$suffix"
$work = Join-Path ([IO.Path]::GetTempPath()) "eisc-interactive-$suffix"
$resultParent = if ($env:LOCALAPPDATA) { $env:LOCALAPPDATA } else { [IO.Path]::GetTempPath() }
$results = Join-Path (Join-Path $resultParent 'EISC-Interactive') ((Get-Date -Format 'yyyyMMdd-HHmmss') + "-$suffix")
$npm = if ($env:OS -eq 'Windows_NT') { 'npm.cmd' } else { 'npm' }
$debug = 'bin\Debug\net9.0'
$api = Join-Path $repo "src\EI.Api\$debug\EI.Api.dll"
$fixture = Join-Path $repo "src\EI.Tests.Persistence\$debug\EI.Tests.Persistence.dll"
$settings = @{}

function Invoke-Checked([string]$Directory, [string]$Command, [string[]]$Arguments) {
    Push-Location $Directory
    try {
        & $Command @Arguments | Out-Host
        if ($LASTEXITCODE -ne 0) { throw "$Command $($Arguments[0]) failed with exit $LASTEXITCODE." }
    }
    finally { Pop-Location }
}
function New-Secret([int]$Length) {
    $bytes = New-Object byte[] $Length
    $random = [Security.Cryptography.RandomNumberGenerator]::Create()
    try { $random.GetBytes($bytes) } finally { $random.Dispose() }
    return [Convert]::ToBase64String($bytes)
}
# Everything secret goes to child processes through the environment.
function Set-Setting([string]$Name, [string]$Value) {
    if (-not $settings.ContainsKey($Name)) { $settings[$Name] = [Environment]::GetEnvironmentVariable($Name) }
    [Environment]::SetEnvironmentVariable($Name, $Value)
}
function Use-Database([string]$Name) {
    Set-Setting 'EISC_INTERACTIVE_DATABASE' $Name
    Set-Setting 'ConnectionStrings__RuntimeDb' "Host=127.0.0.1;Port=5432;Database=$Name;Username=eisc_app;Password=$RuntimePassword;Pooling=true"
}
function Invoke-Walkthrough([string]$Part) {
    Write-Host "`n=== $Part ===" -ForegroundColor Cyan
    $listener = New-Object Net.Sockets.TcpListener ([Net.IPAddress]::Loopback, 0)
    $listener.Start(); $port = $listener.LocalEndpoint.Port; $listener.Stop()
    Set-Setting 'EISC_INTERACTIVE_PORT' "$port"
    # psql in this step needs the password, which the lifecycle scripts reset.
    Set-Setting 'PGPASSWORD' $AdminPassword
    Invoke-Checked $PSScriptRoot 'node' @('journeys.mjs', $Part)
}

foreach ($tool in @('dotnet', 'node', $npm)) {
    if (-not (Get-Command $tool -ErrorAction SilentlyContinue)) { throw "$tool was not found on PATH." }
}

$completed = $false
try {
    New-Item -ItemType Directory -Force -Path $work, $results | Out-Null
    Write-Host "Results: $results"
    Write-Host "`n=== Prepare ===" -ForegroundColor Cyan
    Invoke-Checked $repo 'dotnet' @('build', 'src/EI.sln', '-c', 'Debug', '--nologo', '-v', 'quiet')
    $web = Join-Path $repo 'web'
    Invoke-Checked $web $npm @('ci', '--no-audit', '--no-fund')
    Invoke-Checked $web $npm @('run', 'build')
    Invoke-Checked $PSScriptRoot $npm @('ci', '--ignore-scripts', '--no-audit', '--no-fund')
    $migrations = New-EiscMigrationScript

    Set-Setting 'EISC_INTERACTIVE_DIRECTORY' $work
    Set-Setting 'EISC_INTERACTIVE_RESULTS' $results
    Set-Setting 'EISC_INTERACTIVE_API' $api
    Set-Setting 'EISC_INTERACTIVE_DOTNET' (Get-Command dotnet -CommandType Application | Select-Object -First 1).Source
    Set-Setting 'EISC_INTERACTIVE_WEB_ROOT' (Join-Path $web 'dist')
    $psql = Join-Path $connection.Bin 'psql.exe'
    if (-not (Test-Path -LiteralPath $psql)) { $psql = Join-Path $connection.Bin 'psql' }
    Set-Setting 'EISC_INTERACTIVE_PSQL' $psql
    if ($BrowserPath) { Set-Setting 'EISC_INTERACTIVE_BROWSER_PATH' $BrowserPath }
    Set-Setting 'EISC_INTERACTIVE_ADMIN_PASSWORD' (New-Secret 24)
    Set-Setting 'EISC_INTERACTIVE_ADMIN_SECRET' (New-Secret 20)
    $certificatePassword = New-Secret 24
    Set-Setting 'EISC_INTERACTIVE_CERTIFICATE_PASSWORD' $certificatePassword
    Set-Setting 'Api__ServerCertificatePassword' $certificatePassword

    # The same synthetic people and work as the demo, but in a database labelled
    # test, which the API opens only with real sign-in over HTTPS.
    Use-Database $database
    $common = @{ PostgresBin = $connection.Bin; AdminPassword = $AdminPassword
        RuntimePassword = $RuntimePassword; Database = $database; MigrationPath = $migrations }
    $prepare = Join-Path $repo 'deploy\sql\prepare-demo-workspace.sql'
    & (Join-Path $scripts 'Initialize-EiscPostgres.ps1') @common -SkipWorkerIdentity | Out-Null
    Invoke-EiscSqlFile $connection $database (Join-Path $repo 'tests\seed\DEMO-001.sql')
    Invoke-EiscSqlFile $connection $database $prepare
    Invoke-Checked $repo 'dotnet' @($api, '--prepare-demo-billing')
    Invoke-EiscSqlFile $connection $database $prepare
    Set-Setting 'EISC_ACCEPTANCE_DATABASE' $database
    Set-Setting 'EISC_M2_DB_PASSWORD' $AdminPassword
    Invoke-Checked $repo 'dotnet' @($fixture, '--prepare-interactive')
    # Taken before the walkthrough carries out a disposal, to show that a restore of it reports the disposal.
    $signed = @{ AdminPassword = $AdminPassword; Database = $database; PostgresBin = $connection.Bin; BlobRoot = (Join-Path $work 'signed-in-blobs') }
    $signedFolders = @{ BackupRoot = (Join-Path $work 'signed-in-backups'); RuntimeDirectory = (Join-Path $work 'runtime') }
    $early = (& (Join-Path $scripts 'Backup-EiscRuntime.ps1') @signed -BackupRoot $signedFolders.BackupRoot) -replace '^.* PATH=', ''
    Use-Database $database
    Invoke-Walkthrough 'signed-in'

    # After the disposal the audit chain verifies and nothing is outstanding. A restore of the earlier backup lists it.
    $status = & (Join-Path $scripts 'Get-EiscDatabaseStatus.ps1') @signed | Out-String | ConvertFrom-Json
    if (-not $status.auditChainValid -or @($status.outstandingDisposals).Count -ne 0) { throw 'The database after the disposal is wrong.' }
    $restored = @(& (Join-Path $scripts 'Restore-EiscRuntime.ps1') @signed @signedFolders -BackupPath $early -ConfirmDestructiveRestore 3>$null)
    $status = & (Join-Path $scripts 'Get-EiscDatabaseStatus.ps1') @signed | Out-String | ConvertFrom-Json
    if ($restored -notcontains 'OUTSTANDING_DISPOSALS=1' -or @($status.outstandingDisposals) -notcontains 'SYN-OLD' -or -not $status.auditChainValid) {
        throw "A restore of a backup from before the disposal does not list it: $($restored -join ' ')"
    }
    Write-Host 'M27_DISPOSAL_RESTORE_PASS' -ForegroundColor Green

    $blobs = Join-Path $work 'blobs'
    $lifecycle = @{ AdminPassword = $AdminPassword; Database = $demoDatabase; PostgresBin = $connection.Bin; BlobRoot = $blobs }
    $folders = @{ BackupRoot = (Join-Path $work 'backups'); RuntimeDirectory = (Join-Path $work 'runtime') }
    Write-Host "`n=== Prepare the demo ===" -ForegroundColor Cyan
    & (Join-Path $scripts 'Initialize-EiscDemoDatabase.ps1') @lifecycle -RuntimePassword $RuntimePassword | Out-Null
    Use-Database $demoDatabase
    Invoke-Walkthrough 'demo-before'
    $backup = (& (Join-Path $scripts 'Backup-EiscRuntime.ps1') @lifecycle -BackupRoot $folders.BackupRoot) -replace '^.* PATH=', ''
    & (Join-Path $scripts 'Reset-EiscDemoDatabase.ps1') @lifecycle @folders -RuntimePassword $RuntimePassword `
        -Confirmation "RESET $demoDatabase" | Out-Null
    # The lifecycle scripts clear the connection string that they use themselves.
    Use-Database $demoDatabase
    Invoke-Walkthrough 'demo-after-reset'
    & (Join-Path $scripts 'Restore-EiscRuntime.ps1') @lifecycle @folders -BackupPath $backup -ConfirmDestructiveRestore | Out-Null
    Invoke-Walkthrough 'demo-after-restore'
    $status = & (Join-Path $scripts 'Get-EiscDatabaseStatus.ps1') @lifecycle | Out-String | ConvertFrom-Json
    if (-not $status.consistent) { throw 'The restored demo database is not consistent.' }
    $completed = $true
}
finally {
    foreach ($name in @($settings.Keys)) { [Environment]::SetEnvironmentVariable($name, $settings[$name]) }
    if (-not $completed) {
        Copy-Item -LiteralPath (Join-Path $work 'api.log') -Destination $results -ErrorAction SilentlyContinue
    }
    foreach ($name in @($database, $demoDatabase)) {
        try { Invoke-EiscPostgres $connection 'dropdb' @('--if-exists', '--force', $name) | Out-Null }
        catch { Write-Warning "Remove the disposable database $name by hand: $($_.Exception.Message)" }
    }
    Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue
}

$commit = & git -C $repo rev-parse HEAD
if (@(& git -C $repo status --porcelain).Count -gt 0) { $commit += ' with uncommitted changes' }
Write-Host "`nResults: $results"
Write-Host "M16_INTERACTIVE_ACCEPTANCE_PASS: $commit" -ForegroundColor Green
