<#
.SYNOPSIS
Replaces one EISC database with a backup of it.

.DESCRIPTION
Stops the captured API and worker, checks the backup, restores it beside the
current database, and switches over only when that succeeded. The current
database is backed up first. Blob files are added back, never removed. The
disposal register keeps every entry, so a disposal that the backup predates is
reported as outstanding and is carried out again from the Disposals page.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)] [string]$AdminPassword,
    [Parameter(Mandatory = $true)] [string]$BackupPath,
    [switch]$ConfirmDestructiveRestore,
    [string]$Database = 'eisc',
    [string]$AdminUser = 'postgres',
    [string]$BlobRoot,
    [string]$BackupRoot,
    [string]$RuntimeDirectory,
    [string]$PostgresBin
)

$ErrorActionPreference = 'Stop'
# Set here, not in param(): Windows PowerShell leaves $PSScriptRoot empty there
# when a script is started with -File.
if (-not $BackupRoot) { $BackupRoot = Join-Path $PSScriptRoot 'backups' }
if (-not $RuntimeDirectory) { $RuntimeDirectory = Join-Path $PSScriptRoot 'runtime' }
if (-not $ConfirmDestructiveRestore) { throw 'Restore replaces the database and blobs. Add -ConfirmDestructiveRestore explicitly.' }
Import-Module (Join-Path $PSScriptRoot 'EiscDatabase.psm1') -Force
Assert-EiscDatabaseName $Database
if (-not $BlobRoot) { $BlobRoot = Get-EiscBlobRoot $Database }
$connection = New-EiscConnection $PostgresBin $AdminUser $AdminPassword

$dump = Join-Path $BackupPath "$Database.dump"
if (-not (Test-Path -LiteralPath $dump)) { throw "Backup dump not found: $dump" }
$manifest = Join-Path $BackupPath 'backup.json'
if (Test-Path -LiteralPath $manifest) {
    $expected = (Get-Content -LiteralPath $manifest -Raw | ConvertFrom-Json).dumpSha256
    if ((Get-FileHash -LiteralPath $dump -Algorithm SHA256).Hash -ne $expected) { throw 'The backup dump does not match its recorded checksum.' }
} else { Write-Warning 'This backup predates checksums, so its integrity cannot be checked.' }

$null = Invoke-EiscLifecycleAction 'restore' $Database {
    & (Join-Path $PSScriptRoot 'Stop-EiscRuntime.ps1') -RuntimeDirectory $RuntimeDirectory | Out-Null
    $previous = 'none'
    if (Test-EiscDatabase $connection $Database) {
        $previous = & (Join-Path $PSScriptRoot 'Backup-EiscRuntime.ps1') -AdminPassword $AdminPassword -BackupRoot $BackupRoot `
            -Database $Database -AdminUser $AdminUser -BlobRoot $BlobRoot -PostgresBin $connection.Bin
    }

    # The dump grants rights to these groups, which a new server does not have.
    foreach ($group in @('eisc_runtime', 'eisc_packet_operator', 'eisc_coverage_operator')) {
        if ((Invoke-EiscSql $connection 'postgres' "SELECT 1 FROM pg_roles WHERE rolname='$group';") -ne '1') {
            Invoke-EiscSql $connection 'postgres' "CREATE ROLE $group NOLOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS;" | Out-Null
        }
    }

    $temporary = "${Database}_restoring"
    Invoke-EiscPostgres $connection 'dropdb' @('--if-exists', '--force', $temporary) | Out-Null
    Invoke-EiscPostgres $connection 'createdb' @('-T', 'template0', $temporary) | Out-Null
    try {
        Invoke-EiscPostgres $connection 'pg_restore' @('--exit-on-error', '-d', $temporary, $dump) | Out-Null
        $saved = Join-Path $BackupPath 'blobs'
        if (Test-Path -LiteralPath $saved) {
            New-Item -ItemType Directory -Force -Path $BlobRoot | Out-Null
            Copy-Item -Path (Join-Path $saved '*') -Destination $BlobRoot -Recurse -Force
        }
        $savedRegister = Join-Path $BackupPath 'disposal-register.jsonl'
        if (Test-Path -LiteralPath $savedRegister) {
            $null = Merge-EiscDisposalRegister $savedRegister (Get-EiscDisposalRegisterPath $BlobRoot)
        }
        Switch-EiscDatabase $connection $Database $temporary
    }
    finally {
        if (Test-EiscDatabase $connection $temporary) {
            Invoke-EiscPostgres $connection 'dropdb' @('--force', $temporary) | Out-Null
        }
    }
    "FROM=$BackupPath PREVIOUS=$previous"
}

$pending = @(Get-EiscMigrations | Where-Object { (Get-EiscAppliedMigrations $connection $Database) -notcontains $_ })
if ($pending.Count -gt 0) { Write-Warning "$($pending.Count) migrations are missing from this backup. Run Update-EiscDatabase.ps1 before starting EISC." }
$outstanding = @(Get-EiscOutstandingDisposals $connection $Database $BlobRoot)
if ($outstanding.Count -gt 0) {
    Write-Warning ("This backup predates $($outstanding.Count) disposals. An administrator approves and a supervisor carries them out " +
        "again from the Disposals page before the records are used. Cases: " + ($outstanding -join ', '))
}
Write-Output "OUTSTANDING_DISPOSALS=$($outstanding.Count)"
Write-Output 'WINDOWS_NATIVE_RESTORE_PASS'
