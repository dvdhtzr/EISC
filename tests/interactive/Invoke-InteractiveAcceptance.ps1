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
# Every invented child and parent name, child birth date and EI number in a database (M27 part 6).
function Get-ChildDetails([string]$Name) {
    return @(Invoke-EiscSql $connection $Name @'
SELECT DISTINCT d FROM (
    SELECT display_name AS d FROM person WHERE kind IN ('child','parent') AND display_name IS NOT NULL
    UNION SELECT birth_date::text FROM person WHERE kind='child' AND birth_date IS NOT NULL
    UNION SELECT ei_number FROM "case" WHERE ei_number IS NOT NULL) x
WHERE length(d) >= 4;
'@ | Where-Object { $_ })
}
# The lines of the files that hold any of the details, as file: detail.
function Find-ChildDetails([string[]]$Details, [IO.FileInfo[]]$Files) {
    foreach ($file in $Files) {
        $text = [IO.File]::ReadAllText($file.FullName)
        foreach ($detail in $Details) {
            if ($text.IndexOf($detail, [StringComparison]::OrdinalIgnoreCase) -ge 0) { "$($file.Name): $detail" }
        }
    }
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
    # Every backup from here on is encrypted with a key kept apart from the backups.
    $keyPath = Join-Path $work 'backup-key\backup.key'
    $null = New-EiscBackupKeyFile $keyPath
    Set-Setting 'EISC_BACKUP_KEY' $keyPath
    # Taken before the walkthrough carries out a disposal, to show that a restore of it reports the disposal.
    $signed = @{ AdminPassword = $AdminPassword; Database = $database; PostgresBin = $connection.Bin; BlobRoot = (Join-Path $work 'signed-in-blobs') }
    $signedFolders = @{ BackupRoot = (Join-Path $work 'signed-in-backups'); RuntimeDirectory = (Join-Path $work 'runtime') }
    $early = (& (Join-Path $scripts 'Backup-EiscRuntime.ps1') @signed -BackupRoot $signedFolders.BackupRoot) -replace '^.* PATH=', ''
    Use-Database $database
    Invoke-Walkthrough 'signed-in'
    # Read before the restore below, which takes the database back to before the walkthrough added its people.
    $signedDetails = Get-ChildDetails $database

    # After the disposal the audit chain verifies and nothing is outstanding. A restore of the earlier backup lists it.
    $status = & (Join-Path $scripts 'Get-EiscDatabaseStatus.ps1') @signed | Out-String | ConvertFrom-Json
    if (-not $status.auditChainValid -or @($status.outstandingDisposals).Count -ne 0) { throw 'The database after the disposal is wrong.' }
    # The backup cannot be read without its key: no plain dump, no plain file, and a restore without the key, with
    # another key or from a changed copy is refused before the database is touched (M27 part 5).
    $recorded = Get-Content -LiteralPath (Join-Path $early 'backup.json') -Raw | ConvertFrom-Json
    $sealed = @(Get-ChildItem -LiteralPath $early -Recurse -File | Where-Object Name -ne 'backup.json')
    if (-not $recorded.encrypted -or $recorded.keyId -ne (Read-EiscBackupKey $keyPath).Id -or
        @($sealed | Where-Object { $_.Extension -ne '.enc' -or -not (Get-EiscBackupFileKeyId $_.FullName) }).Count -ne 0) {
        throw "The backup is not encrypted throughout: $($sealed.Name -join ', ')"
    }
    $before = Invoke-EiscSql $connection $database 'SELECT count(*) FROM disposal_record;'
    $otherKey = Join-Path $work 'other-key\backup.key'
    $null = New-EiscBackupKeyFile $otherKey
    $changed = Join-Path $work 'changed-backup'
    Copy-Item -LiteralPath $early -Destination $changed -Recurse
    $dump = Join-Path $changed "$database.dump.enc"
    $bytes = [IO.File]::ReadAllBytes($dump); $bytes[60] = $bytes[60] -bxor 1; [IO.File]::WriteAllBytes($dump, $bytes)
    $refusals = @(
        @{ Reason = 'This backup is encrypted'; Path = $early; Key = '' },
        @{ Reason = 'needs backup key'; Path = $early; Key = $otherKey },
        @{ Reason = 'does not match its recorded checksum'; Path = $changed; Key = $keyPath })
    foreach ($case in $refusals) {
        $message = ''
        $env:EISC_BACKUP_KEY = $case.Key
        try { & (Join-Path $scripts 'Restore-EiscRuntime.ps1') @signed @signedFolders -BackupPath $case.Path -ConfirmDestructiveRestore -KeyPath $case.Key | Out-Null }
        catch { $message = $_.Exception.Message }
        finally { $env:EISC_BACKUP_KEY = $keyPath }
        if ($message -notlike "*$($case.Reason)*") { throw "A restore was not refused for '$($case.Reason)': $message" }
    }
    if ((Invoke-EiscSql $connection $database 'SELECT count(*) FROM disposal_record;') -ne $before) { throw 'A refused restore changed the database.' }
    Write-Host 'M27_ENCRYPTED_BACKUP_REFUSED_PASS' -ForegroundColor Green
    $restored = @(& (Join-Path $scripts 'Restore-EiscRuntime.ps1') @signed @signedFolders -BackupPath $early -ConfirmDestructiveRestore 3>$null)
    $status = & (Join-Path $scripts 'Get-EiscDatabaseStatus.ps1') @signed | Out-String | ConvertFrom-Json
    if ($restored -notcontains 'OUTSTANDING_DISPOSALS=1' -or @($status.outstandingDisposals) -notcontains 'SYN-OLD' -or -not $status.auditChainValid) {
        throw "A restore of a backup from before the disposal does not list it: $($restored -join ' ')"
    }
    Write-Host 'M27_DISPOSAL_RESTORE_PASS' -ForegroundColor Green
    Write-Host 'M27_ENCRYPTED_BACKUP_RESTORE_PASS' -ForegroundColor Green

    $blobs = Join-Path $work 'blobs'
    $lifecycle = @{ AdminPassword = $AdminPassword; Database = $demoDatabase; PostgresBin = $connection.Bin; BlobRoot = $blobs }
    $folders = @{ BackupRoot = (Join-Path $work 'backups'); RuntimeDirectory = (Join-Path $work 'runtime') }
    Write-Host "`n=== Prepare the demo ===" -ForegroundColor Cyan
    & (Join-Path $scripts 'Initialize-EiscDemoDatabase.ps1') @lifecycle -RuntimePassword $RuntimePassword | Out-Null
    Use-Database $demoDatabase
    Invoke-Walkthrough 'demo-before'
    $backup = (& (Join-Path $scripts 'Backup-EiscRuntime.ps1') @lifecycle -BackupRoot $folders.BackupRoot) -replace '^.* PATH=', ''
    # The demo documents are in the backup, each encrypted, with no plain copy.
    $files = @(Get-ChildItem -LiteralPath (Join-Path $backup 'blobs') -Recurse -File)
    if ($files.Count -eq 0 -or @($files | Where-Object { $_.Extension -ne '.enc' -or -not (Get-EiscBackupFileKeyId $_.FullName) }).Count -ne 0) {
        throw 'The documents in the backup are not encrypted.'
    }
    # A changed document stops the restore before anything changes.
    $changed = Join-Path $work 'changed-demo-backup'
    Copy-Item -LiteralPath $backup -Destination $changed -Recurse
    $blob = @(Get-ChildItem -LiteralPath (Join-Path $changed 'blobs') -Recurse -File)[0].FullName
    $bytes = [IO.File]::ReadAllBytes($blob); $bytes[60] = $bytes[60] -bxor 1; [IO.File]::WriteAllBytes($blob, $bytes)
    $message = ''
    try { & (Join-Path $scripts 'Restore-EiscRuntime.ps1') @lifecycle @folders -BackupPath $changed -ConfirmDestructiveRestore | Out-Null }
    catch { $message = $_.Exception.Message }
    if ($message -notlike '*changed or damaged*') { throw "A changed document did not stop the restore: $message" }
    Write-Host 'M27_ENCRYPTED_BLOBS_PASS' -ForegroundColor Green
    & (Join-Path $scripts 'Reset-EiscDemoDatabase.ps1') @lifecycle @folders -RuntimePassword $RuntimePassword `
        -Confirmation "RESET $demoDatabase" | Out-Null
    # The lifecycle scripts clear the connection string that they use themselves.
    Use-Database $demoDatabase
    Invoke-Walkthrough 'demo-after-reset'
    & (Join-Path $scripts 'Restore-EiscRuntime.ps1') @lifecycle @folders -BackupPath $backup -ConfirmDestructiveRestore | Out-Null
    Invoke-Walkthrough 'demo-after-restore'
    $status = & (Join-Path $scripts 'Get-EiscDatabaseStatus.ps1') @lifecycle | Out-String | ConvertFrom-Json
    if (-not $status.consistent) { throw 'The restored demo database is not consistent.' }

    # No invented name, birth date or EI number in any log or in any address the browser used (M27 part 6). The
    # documents and backups hold them by design, so only logs and addresses are read.
    $details = @(@($signedDetails) + @(Get-ChildDetails $database) + @(Get-ChildDetails $demoDatabase) | Sort-Object -Unique)
    if ($details -notcontains 'Maya Example' -or $details -notcontains 'Synthetic Leak' -or $details -notcontains 'SYN-EI-LEAK') {
        throw "The invented details to look for are missing: $($details -join ', ')"
    }
    $logs = @(@(Get-ChildItem -LiteralPath $work -Recurse -File -Include '*.log', '*.jsonl' |
            Where-Object { $_.FullName -notmatch '\\(blobs|signed-in-blobs|backups|signed-in-backups|changed-[^\\]*)\\' }) +
        @(Get-ChildItem -LiteralPath $results -File -Include 'walkthrough-*.log', 'addresses-*.txt' -Recurse) +
        @(Get-Item -LiteralPath (Join-Path $scripts 'backups\lifecycle-audit.jsonl') -ErrorAction SilentlyContinue))
    if (@($logs | Where-Object Name -eq 'api.log').Count -eq 0 -or @($logs | Where-Object Name -like 'addresses-*').Count -lt 4) {
        throw "The logs to scan are missing: $($logs.Name -join ', ')"
    }
    # The scan must find a detail that is there.
    $canary = Join-Path $work 'canary.log'
    Set-Content -LiteralPath $canary -Value "GET /api/workspace/cases?child=$($details[0])"
    if (@(Find-ChildDetails $details @(Get-Item -LiteralPath $canary)).Count -ne 1) { throw 'The scan missed a planted detail.' }
    Remove-Item -LiteralPath $canary
    $found = @(Find-ChildDetails $details $logs)
    if ($found.Count -gt 0) { throw "Child details are in logs or addresses:`n$($found -join "`n")" }
    $addresses = @($logs | Where-Object Name -like 'addresses-*' | ForEach-Object { Get-Content -LiteralPath $_.FullName }).Count
    Write-Host "M27_CLEAN_LOGS_PASS: $($details.Count) details, $($logs.Count) files, $addresses addresses" -ForegroundColor Green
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
