<#
.SYNOPSIS
Permanently labels an ordinary EISC database as test or live.

.DESCRIPTION
EISC opens a live database only with -DataMode live, and never in Demo Mode.
A database that holds synthetic seed data cannot become live. Demo databases
are labelled automatically. The label cannot be changed afterwards.

.PARAMETER Confirmation
Must be exactly "LABEL ", the database name, a space and the profile.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)] [string]$AdminPassword,
    [Parameter(Mandatory = $true)] [string]$Database,
    [Parameter(Mandatory = $true)] [ValidateSet('test', 'live')] [string]$DatabaseProfile,
    [Parameter(Mandatory = $true)] [string]$Confirmation,
    [string]$AdminUser = 'postgres',
    [string]$PostgresBin
)

$ErrorActionPreference = 'Stop'
Import-Module (Join-Path $PSScriptRoot 'EiscDatabase.psm1') -Force
Assert-EiscDatabaseName $Database
$DatabaseProfile = $DatabaseProfile.ToLowerInvariant()
if ($Confirmation -cne "LABEL $Database $DatabaseProfile") { throw "This label is permanent. Supply -Confirmation 'LABEL $Database $DatabaseProfile'." }
if ($Database -match '^eisc_(demo|accept)(_|$)') { throw "Refused: $Database has a name reserved for demo or test databases." }
$connection = New-EiscConnection $PostgresBin $AdminUser $AdminPassword
if (-not (Test-EiscDatabase $connection $Database)) { throw "Database $Database does not exist." }
$pending = @(Get-EiscMigrations | Where-Object { (Get-EiscAppliedMigrations $connection $Database) -notcontains $_ })
if ($pending.Count -gt 0) { throw "$Database is not up to date. Run Update-EiscDatabase.ps1 first." }
$current = Get-EiscDatabaseProfile $connection $Database
if ($current -ne 'unclassified') { throw "Refused: $Database is already labelled $current." }

$null = Invoke-EiscLifecycleAction 'set-profile' $Database {
    Invoke-EiscSql $connection $Database "INSERT INTO database_profile(profile) VALUES('$DatabaseProfile');" | Out-Null
    "PROFILE=$DatabaseProfile"
}
Write-Output "EISC_DATABASE_PROFILE_PASS DATABASE=$Database PROFILE=$DatabaseProfile"
