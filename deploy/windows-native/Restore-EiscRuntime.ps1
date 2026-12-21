[CmdletBinding(SupportsShouldProcess)]
param(
    [Parameter(Mandatory = $true)] [string]$AdminPassword,
    [Parameter(Mandatory = $true)] [string]$BackupPath,
    [switch]$ConfirmDestructiveRestore,
    [string]$Database = 'eisc',
    [string]$AdminUser = 'postgres',
    [string]$BlobRoot = (Join-Path $PSScriptRoot '..\..\data\blobs')
)

$ErrorActionPreference = 'Stop'
if (-not $ConfirmDestructiveRestore) { throw 'Restore replaces the database and blobs. Add -ConfirmDestructiveRestore explicitly.' }
$dump = Join-Path $BackupPath "$Database.dump"
if (-not (Test-Path -LiteralPath $dump)) { throw "Backup dump not found: $dump" }
$psql = Get-ChildItem 'C:\Program Files\PostgreSQL' -Filter pg_restore.exe -Recurse -ErrorAction SilentlyContinue | Select-Object -First 1
if (-not $psql) { throw 'pg_restore.exe was not found under C:\Program Files\PostgreSQL.' }
$env:PGPASSWORD = $AdminPassword
try {
    $drop = Get-ChildItem 'C:\Program Files\PostgreSQL' -Filter psql.exe -Recurse | Select-Object -First 1
    & $drop.FullName -h 127.0.0.1 -U $AdminUser -d postgres -v ON_ERROR_STOP=1 -c "SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE datname = '$Database' AND pid <> pg_backend_pid(); DROP DATABASE IF EXISTS $Database; CREATE DATABASE $Database;"
    & $psql.FullName -h 127.0.0.1 -U $AdminUser -d $Database -v ON_ERROR_STOP=1 $dump
    if ($LASTEXITCODE -ne 0) { throw 'PostgreSQL restore failed.' }
} finally { Remove-Item Env:PGPASSWORD -ErrorAction SilentlyContinue }
$savedBlobs = Join-Path $BackupPath 'blobs'
if (Test-Path -LiteralPath $savedBlobs) {
    New-Item -ItemType Directory -Force -Path $BlobRoot | Out-Null
    Copy-Item -LiteralPath (Join-Path $savedBlobs '*') -Destination $BlobRoot -Recurse -Force
}
Write-Output 'WINDOWS_NATIVE_RESTORE_PASS'
