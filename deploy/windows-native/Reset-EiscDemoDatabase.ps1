<#
.SYNOPSIS
Rebuilds a disposable demo database from migrations and the DEMO-001 seed.

.DESCRIPTION
Works only on eisc_demo and eisc_demo_* databases that hold the synthetic
agency. Stops the captured API and worker and backs the database up. The new
database is built beside the old one, which is replaced only when the new one
is complete. Files the new database does not use move into the backup.

.PARAMETER Confirmation
Must be exactly "RESET " followed by the database name.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)] [string]$AdminPassword,
    [Parameter(Mandatory = $true)] [string]$RuntimePassword,
    [Parameter(Mandatory = $true)] [string]$Confirmation,
    [string]$Database = 'eisc_demo',
    [string]$AdminUser = 'postgres',
    [string]$BlobRoot,
    [string]$BackupRoot,
    [string]$RuntimeDirectory,
    [string]$PostgresBin,
    [string]$KeyPath
)

$ErrorActionPreference = 'Stop'
# Set here, not in param(): Windows PowerShell leaves $PSScriptRoot empty there
# when a script is started with -File.
if (-not $BackupRoot) { $BackupRoot = Join-Path $PSScriptRoot 'backups' }
if (-not $RuntimeDirectory) { $RuntimeDirectory = Join-Path $PSScriptRoot 'runtime' }
Import-Module (Join-Path $PSScriptRoot 'EiscDatabase.psm1') -Force
Assert-EiscDatabaseName $Database
Assert-EiscDisposableDatabase $Database
if ($Confirmation -cne "RESET $Database") { throw "Reset replaces all data in $Database. Supply -Confirmation 'RESET $Database'." }
if (-not $BlobRoot) { $BlobRoot = Get-EiscBlobRoot $Database }
$connection = New-EiscConnection $PostgresBin $AdminUser $AdminPassword
if (-not (Test-EiscDatabase $connection $Database)) { throw "Database $Database does not exist. Create it with Initialize-EiscDemoDatabase.ps1." }
Assert-EiscNotLive $connection $Database
$agency = Invoke-EiscSql $connection $Database 'SELECT id FROM agency;'
if ($agency -and $agency -ne 'AGY-A') { throw "Refused: $Database belongs to agency $agency, not the synthetic AGY-A." }

$detail = Invoke-EiscLifecycleAction 'reset' $Database {
    & (Join-Path $PSScriptRoot 'Stop-EiscRuntime.ps1') -RuntimeDirectory $RuntimeDirectory | Out-Null
    $backup = & (Join-Path $PSScriptRoot 'Backup-EiscRuntime.ps1') -AdminPassword $AdminPassword -BackupRoot $BackupRoot `
        -Database $Database -AdminUser $AdminUser -BlobRoot $BlobRoot -PostgresBin $connection.Bin -KeyPath $KeyPath

    $temporary = "${Database}_rebuilding"
    Invoke-EiscPostgres $connection 'dropdb' @('--if-exists', '--force', $temporary) | Out-Null
    try {
        & (Join-Path $PSScriptRoot 'Initialize-EiscDemoDatabase.ps1') -PostgresBin $connection.Bin -AdminPassword $AdminPassword `
            -RuntimePassword $RuntimePassword -Database $temporary -AdminUser $AdminUser -BlobRoot $BlobRoot | Out-Null
        Switch-EiscDatabase $connection $Database $temporary
    }
    finally {
        if (Test-EiscDatabase $connection $temporary) {
            Invoke-EiscPostgres $connection 'dropdb' @('--force', $temporary) | Out-Null
        }
    }
    $removed = Join-Path ($backup -replace '^.* PATH=', '') 'removed-blobs'
    "MOVED_BLOBS=$(Move-EiscOrphanBlobs $connection $Database $BlobRoot $removed) $backup"
}
Write-Output "EISC_DEMO_RESET_PASS $detail"
