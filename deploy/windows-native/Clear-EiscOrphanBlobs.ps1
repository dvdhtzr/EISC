<#
.SYNOPSIS
Moves blob files that a demo database does not record into the backup folder.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)] [string]$AdminPassword,
    [string]$Database = 'eisc_demo',
    [string]$AdminUser = 'postgres',
    [string]$BackupRoot,
    [string]$PostgresBin
)

$ErrorActionPreference = 'Stop'
# Set here, not in param(): Windows PowerShell leaves $PSScriptRoot empty there
# when a script is started with -File.
if (-not $BackupRoot) { $BackupRoot = Join-Path $PSScriptRoot 'backups' }
Import-Module (Join-Path $PSScriptRoot 'EiscDatabase.psm1') -Force
Assert-EiscDatabaseName $Database
Assert-EiscDisposableDatabase $Database
$connection = New-EiscConnection $PostgresBin $AdminUser $AdminPassword
Assert-EiscNotLive $connection $Database

$detail = Invoke-EiscLifecycleAction 'clear-orphan-blobs' $Database {
    $destination = Join-Path $BackupRoot ((Get-Date -Format 'yyyyMMdd-HHmmss-fff') + "-$Database-removed-blobs")
    "MOVED=$(Move-EiscOrphanBlobs $connection $Database (Get-EiscBlobRoot $Database) $destination) PATH=$destination"
}
Write-Output "EISC_ORPHAN_BLOBS_PASS $detail"
