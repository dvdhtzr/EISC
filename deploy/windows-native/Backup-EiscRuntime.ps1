[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)] [string]$AdminPassword,
    [string]$BackupRoot = (Join-Path $PSScriptRoot 'backups'),
    [string]$Database = 'eisc',
    [string]$AdminUser = 'postgres',
    [string]$BlobRoot = (Join-Path $PSScriptRoot '..\..\data\blobs')
    ,[switch]$DisposableOnly
)

$ErrorActionPreference = 'Stop'
if ($DisposableOnly -and $Database -notmatch '^eisc_accept_[a-z0-9]+$') { throw 'DisposableOnly permits only an acceptance database.' }
$psql = Get-ChildItem 'C:\Program Files\PostgreSQL' -Filter pg_dump.exe -Recurse -ErrorAction SilentlyContinue | Select-Object -First 1
if (-not $psql) { throw 'pg_dump.exe was not found under C:\Program Files\PostgreSQL.' }
$stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
$destination = Join-Path $BackupRoot $stamp
New-Item -ItemType Directory -Force -Path $destination | Out-Null
$env:PGPASSWORD = $AdminPassword
try {
    & $psql.FullName -h 127.0.0.1 -U $AdminUser -d $Database -F c -f (Join-Path $destination "$Database.dump")
    if ($LASTEXITCODE -ne 0) { throw 'PostgreSQL backup failed.' }
} finally { Remove-Item Env:PGPASSWORD -ErrorAction SilentlyContinue }
if (Test-Path -LiteralPath $BlobRoot) {
    Copy-Item -LiteralPath $BlobRoot -Destination (Join-Path $destination 'blobs') -Recurse
}
Write-Output "WINDOWS_NATIVE_BACKUP_PASS PATH=$destination"
