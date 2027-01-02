<#
.SYNOPSIS
Backs up one EISC database and its blob files, encrypted with the backup key, and records a checksum.

.DESCRIPTION
The dump, every blob file and the disposal register are encrypted with the key file named by -KeyPath or by the
EISC_BACKUP_KEY environment variable. Create one with New-EiscBackupKey.ps1 and keep it apart from the backups, with
a second copy held by another person: a lost key means a lost backup. The dump goes straight from pg_dump into the
encrypted file, so it is never on disk in plain text.

Without a key only a demo database, which holds invented data, is backed up, and then in plain files.
The browser authentication key is not included. Back it up separately.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)] [string]$AdminPassword,
    [string]$BackupRoot,
    [string]$Database = 'eisc',
    [string]$AdminUser = 'postgres',
    [string]$BlobRoot,
    [string]$PostgresBin,
    [string]$KeyPath
)

$ErrorActionPreference = 'Stop'
# Set here, not in param(): Windows PowerShell leaves $PSScriptRoot empty there
# when a script is started with -File.
if (-not $BackupRoot) { $BackupRoot = Join-Path $PSScriptRoot 'backups' }
Import-Module (Join-Path $PSScriptRoot 'EiscDatabase.psm1') -Force
Assert-EiscDatabaseName $Database
if (-not $BlobRoot) { $BlobRoot = Get-EiscBlobRoot $Database }
$connection = New-EiscConnection $PostgresBin $AdminUser $AdminPassword
$key = Resolve-EiscBackupKey $KeyPath $BackupRoot

$path = Invoke-EiscLifecycleAction 'backup' $Database {
    if (-not (Test-EiscDatabase $connection $Database)) { throw "Database $Database does not exist." }
    if (-not $key -and (Get-EiscDatabaseProfile $connection $Database) -ne 'demo') {
        throw ("Backups are encrypted. Give -KeyPath, or set EISC_BACKUP_KEY, to the backup key file. " +
            "Create one with New-EiscBackupKey.ps1 and keep it apart from the backups.")
    }
    $destination = Join-Path $BackupRoot ((Get-Date -Format 'yyyyMMdd-HHmmss-fff') + "-$Database")
    New-Item -ItemType Directory -Path $destination | Out-Null
    $register = Get-EiscDisposalRegisterPath $BlobRoot
    $savedBlobs = Join-Path $destination 'blobs'

    # Blobs are added before the rows that use them and are never changed, so
    # copying them after the dump always includes every file the dump needs.
    if ($key) {
        $dump = Join-Path $destination "$Database.dump.enc"
        Invoke-EiscPostgresStream $connection 'pg_dump' @('-d', $Database, '-F', 'c') { param($stream) Protect-EiscBackupStream $key $stream $dump }
        if (Test-Path -LiteralPath $BlobRoot) {
            $root = (Resolve-Path -LiteralPath $BlobRoot).Path.TrimEnd('\')
            foreach ($file in Get-ChildItem -LiteralPath $root -Recurse -File) {
                $target = Join-Path $savedBlobs ($file.FullName.Substring($root.Length + 1) + '.enc')
                New-Item -ItemType Directory -Force -Path (Split-Path -Parent $target) | Out-Null
                Protect-EiscBackupFile $key $file.FullName $target
            }
        }
        # The disposal register travels with the backup. A restore keeps the newest register, not this copy alone.
        if (Test-Path -LiteralPath $register) { Protect-EiscBackupFile $key $register (Join-Path $destination 'disposal-register.jsonl.enc') }
    }
    else {
        $dump = Join-Path $destination "$Database.dump"
        Invoke-EiscPostgres $connection 'pg_dump' @('-d', $Database, '-F', 'c', '-f', $dump) | Out-Null
        if (Test-Path -LiteralPath $BlobRoot) { Copy-Item -LiteralPath $BlobRoot -Destination $savedBlobs -Recurse }
        if (Test-Path -LiteralPath $register) { Copy-Item -LiteralPath $register -Destination (Join-Path $destination 'disposal-register.jsonl') }
    }

    [ordered]@{
        schema = 'eisc.backup.v2'
        database = $Database
        createdUtc = [DateTime]::UtcNow.ToString('o')
        lastMigration = Get-EiscAppliedMigrations $connection $Database | Select-Object -Last 1
        encrypted = [bool]$key
        keyId = if ($key) { $key.Id } else { $null }
        dumpFile = Split-Path -Leaf $dump
        dumpSha256 = (Get-FileHash -LiteralPath $dump -Algorithm SHA256).Hash.ToLowerInvariant()
    } | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $destination 'backup.json') -Encoding ascii
    $destination
}
if (-not $key) { Write-Warning 'This demo backup is not encrypted. It holds invented data only.' }
Write-Output "WINDOWS_NATIVE_BACKUP_PASS PATH=$path"
