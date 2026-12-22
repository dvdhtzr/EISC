[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][string]$AdminPassword,
    [Parameter(Mandatory=$true)][string]$RuntimePassword,
    [Parameter(Mandatory=$true)][string]$Database,
    [Parameter(Mandatory=$true)][string]$Confirmation,
    [string]$BackupRoot,
    [string]$BlobRoot,
    [string]$MigrationPath,
    [string]$SeedPath,
    [switch]$DisposableOnly
)
$ErrorActionPreference='Stop'
if ([string]::IsNullOrWhiteSpace($BackupRoot)) { $BackupRoot=Join-Path $PSScriptRoot 'backups' }
if ([string]::IsNullOrWhiteSpace($BlobRoot)) { $BlobRoot=Join-Path $PSScriptRoot '..\..\data\blobs' }
if ([string]::IsNullOrWhiteSpace($MigrationPath)) { $MigrationPath=Join-Path $PSScriptRoot '..\local-runtime\database-migrations.sql' }
if ([string]::IsNullOrWhiteSpace($SeedPath)) { $SeedPath=Join-Path $PSScriptRoot '..\..\tests\seed\DEMO-001.sql' }
if ($Confirmation -ne 'RESET-DISPOSABLE-DATABASE') { throw 'Explicit reset confirmation is required.' }
if (-not $DisposableOnly -or $Database -notmatch '^eisc_accept_[a-z0-9]+$') { throw 'Reset is restricted to disposable acceptance databases.' }
$psql=Get-ChildItem 'C:\Program Files\PostgreSQL' -Filter psql.exe -Recurse | Select-Object -First 1
$dropdb=Join-Path $psql.DirectoryName 'dropdb.exe'; $createdb=Join-Path $psql.DirectoryName 'createdb.exe'
$env:PGPASSWORD=$AdminPassword
try {
  $backup=& (Join-Path $PSScriptRoot 'Backup-EiscRuntime.ps1') -AdminPassword $AdminPassword -Database $Database -BackupRoot $BackupRoot -BlobRoot $BlobRoot -DisposableOnly
  if ($LASTEXITCODE -ne 0) { throw 'Pre-reset backup failed.' }
  $env:PGPASSWORD=$AdminPassword
  & $dropdb -h 127.0.0.1 -U postgres --if-exists $Database | Out-Null
  & $createdb -h 127.0.0.1 -U postgres $Database
  if ($LASTEXITCODE -ne 0) { throw 'Database rebuild failed.' }
  Get-Content -Raw $MigrationPath | & $psql.FullName -h 127.0.0.1 -U postgres -d $Database -v ON_ERROR_STOP=1
  if ($LASTEXITCODE -ne 0) { throw 'Migration application failed.' }
  & $psql.FullName -h 127.0.0.1 -U postgres -d $Database -v ON_ERROR_STOP=1 -f $SeedPath
  if ($LASTEXITCODE -ne 0) { throw 'DEMO-001 reseed failed.' }
  Write-Output 'WINDOWS_NATIVE_RESET_PASS'
} finally { Remove-Item Env:PGPASSWORD -ErrorAction SilentlyContinue }
