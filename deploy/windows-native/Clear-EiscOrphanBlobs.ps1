<#
.SYNOPSIS
Moves blob files that a demo database does not record into the backup folder.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)] [string]$AdminPassword,
    [string]$Database = 'eisc_demo',
    [string]$AdminUser = 'postgres',
    [string]$BackupRoot = (Join-Path $PSScriptRoot 'backups'),
    [string]$PostgresBin
)

$ErrorActionPreference = 'Stop'
Import-Module (Join-Path $PSScriptRoot 'EiscDatabase.psm1') -Force
Assert-EiscDatabaseName $Database
Assert-EiscDisposableDatabase $Database
$connection = New-EiscConnection $PostgresBin $AdminUser $AdminPassword

$detail = Invoke-EiscLifecycleAction 'clear-orphan-blobs' $Database {
    $destination = Join-Path $BackupRoot ((Get-Date -Format 'yyyyMMdd-HHmmss-fff') + "-$Database-removed-blobs")
    "MOVED=$(Move-EiscOrphanBlobs $connection $Database (Get-EiscBlobRoot $Database) $destination) PATH=$destination"
}
Write-Output "EISC_ORPHAN_BLOBS_PASS $detail"
