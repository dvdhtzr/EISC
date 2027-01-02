<#
.SYNOPSIS
Backs up one EISC database and its blob files, and records a checksum.

.DESCRIPTION
The browser authentication key is not included. Back it up separately.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)] [string]$AdminPassword,
    [string]$BackupRoot,
    [string]$Database = 'eisc',
    [string]$AdminUser = 'postgres',
    [string]$BlobRoot,
    [string]$PostgresBin
)

$ErrorActionPreference = 'Stop'
# Set here, not in param(): Windows PowerShell leaves $PSScriptRoot empty there
# when a script is started with -File.
if (-not $BackupRoot) { $BackupRoot = Join-Path $PSScriptRoot 'backups' }
Import-Module (Join-Path $PSScriptRoot 'EiscDatabase.psm1') -Force
Assert-EiscDatabaseName $Database
if (-not $BlobRoot) { $BlobRoot = Get-EiscBlobRoot $Database }
$connection = New-EiscConnection $PostgresBin $AdminUser $AdminPassword

$path = Invoke-EiscLifecycleAction 'backup' $Database {
    if (-not (Test-EiscDatabase $connection $Database)) { throw "Database $Database does not exist." }
    $destination = Join-Path $BackupRoot ((Get-Date -Format 'yyyyMMdd-HHmmss-fff') + "-$Database")
    New-Item -ItemType Directory -Path $destination | Out-Null
    $dump = Join-Path $destination "$Database.dump"

    # Blobs are added before the rows that use them and are never changed, so
    # copying them after the dump always includes every file the dump needs.
    Invoke-EiscPostgres $connection 'pg_dump' @('-d', $Database, '-F', 'c', '-f', $dump) | Out-Null
    if (Test-Path -LiteralPath $BlobRoot) {
        Copy-Item -LiteralPath $BlobRoot -Destination (Join-Path $destination 'blobs') -Recurse
    }
    # The disposal register travels with the backup. A restore keeps the newest register, not this copy alone.
    $register = Get-EiscDisposalRegisterPath $BlobRoot
    if (Test-Path -LiteralPath $register) { Copy-Item -LiteralPath $register -Destination (Join-Path $destination 'disposal-register.jsonl') }

    [ordered]@{
        schema = 'eisc.backup.v1'
        database = $Database
        createdUtc = [DateTime]::UtcNow.ToString('o')
        lastMigration = Get-EiscAppliedMigrations $connection $Database | Select-Object -Last 1
        dumpSha256 = (Get-FileHash -LiteralPath $dump -Algorithm SHA256).Hash.ToLowerInvariant()
    } | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $destination 'backup.json') -Encoding ascii
    $destination
}
Write-Output "WINDOWS_NATIVE_BACKUP_PASS PATH=$path"
