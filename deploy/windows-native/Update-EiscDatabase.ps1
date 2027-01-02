<#
.SYNOPSIS
Applies the migrations an existing EISC database is missing.

.DESCRIPTION
Stops the captured API and worker, backs up the database, applies only the
missing migrations and then the runtime role's grants. Safe to run again.
Generating the migration script needs the .NET SDK; supply -MigrationPath to
use one made elsewhere with "dotnet ef migrations script --idempotent".
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)] [string]$AdminPassword,
    [string]$Database = 'eisc',
    [string]$AdminUser = 'postgres',
    [string]$MigrationPath,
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
if (-not $BlobRoot) { $BlobRoot = Get-EiscBlobRoot $Database }
$connection = New-EiscConnection $PostgresBin $AdminUser $AdminPassword
if (-not (Test-EiscDatabase $connection $Database)) { throw "Database $Database does not exist. Create it with Initialize-EiscPostgres.ps1." }
$before = @(Get-EiscAppliedMigrations $connection $Database)
if ($before.Count -eq 0) { throw "$Database has no migration history. Create it with Initialize-EiscPostgres.ps1." }

$detail = Invoke-EiscLifecycleAction 'update' $Database {
    if (-not $MigrationPath) { $MigrationPath = New-EiscMigrationScript }
    & (Join-Path $PSScriptRoot 'Stop-EiscRuntime.ps1') -RuntimeDirectory $RuntimeDirectory | Out-Null
    $backup = & (Join-Path $PSScriptRoot 'Backup-EiscRuntime.ps1') -AdminPassword $AdminPassword -BackupRoot $BackupRoot `
        -Database $Database -AdminUser $AdminUser -BlobRoot $BlobRoot -PostgresBin $connection.Bin -KeyPath $KeyPath
    Invoke-EiscSqlFile $connection $Database $MigrationPath
    Invoke-EiscSqlFile $connection $Database (Join-Path $PSScriptRoot '..\sql\provision-runtime-role.sql')
    "APPLIED=$(@(Get-EiscAppliedMigrations $connection $Database).Count - $before.Count) $backup"
}
Write-Output "EISC_DATABASE_UPDATE_PASS $detail"
