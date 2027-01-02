<#
.SYNOPSIS
Creates the key file that encrypts EISC backups.

.DESCRIPTION
Keep the key apart from the backups, and give a second copy to another person: a lost key means a lost backup, and
a new key cannot read old backups. Only the current Windows account can read the file. Point Backup-EiscRuntime.ps1
and Restore-EiscRuntime.ps1 at it with -KeyPath, or set the EISC_BACKUP_KEY environment variable to its path.
#>
[CmdletBinding()]
param([Parameter(Mandatory = $true)] [string]$Path)

$ErrorActionPreference = 'Stop'
Import-Module (Join-Path $PSScriptRoot 'EiscDatabase.psm1') -Force
$id = New-EiscBackupKeyFile $Path
Write-Warning 'Copy this key file to removable media held by a second person. Without it the backups cannot be restored.'
Write-Output "EISC_BACKUP_KEY_CREATED KEY_ID=$id PATH=$([IO.Path]::GetFullPath($Path))"
