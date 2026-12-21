[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)] [string]$RuntimePassword,
    [string]$RuntimeDirectory = (Join-Path $PSScriptRoot 'runtime'),
    [string]$BlobRoot = (Join-Path $PSScriptRoot '..\..\data\blobs')
)

$ErrorActionPreference = 'Stop'
$status = & (Join-Path $PSScriptRoot 'Get-EiscRuntimeStatus.ps1') -RuntimeDirectory $RuntimeDirectory -BlobRoot $BlobRoot | ConvertFrom-Json
if (-not $status.worker.running) { throw 'Native worker is not running.' }

$psql = Get-ChildItem 'C:\Program Files\PostgreSQL' -Filter psql.exe -Recurse -ErrorAction SilentlyContinue | Select-Object -First 1
if (-not $psql) { throw 'psql.exe was not found.' }
$env:PGPASSWORD = $RuntimePassword
try {
    $probe = & $psql.FullName -h 127.0.0.1 -U eisc_app -d eisc -tAc "SELECT current_database() || ':' || current_user;"
    if ($LASTEXITCODE -ne 0 -or $probe -notmatch '^eisc:eisc_app') { throw 'Runtime database connectivity failed.' }
} finally { Remove-Item Env:PGPASSWORD -ErrorAction SilentlyContinue }

New-Item -ItemType Directory -Force -Path $BlobRoot | Out-Null
$probe = Join-Path $BlobRoot '.qualification-probe'
try {
    [IO.File]::WriteAllText($probe, 'eisc-native-qualification')
    if ((Get-Content -LiteralPath $probe -Raw) -ne 'eisc-native-qualification') {
        throw 'Blob root read-after-write verification failed.'
    }
} finally {
    Remove-Item -LiteralPath $probe -Force -ErrorAction SilentlyContinue
}
Write-Output 'WINDOWS_NATIVE_RUNTIME_STATUS_PASS'
Write-Output 'WINDOWS_NATIVE_DATABASE_CONNECTIVITY_PASS'
Write-Output 'WINDOWS_NATIVE_QUALIFICATION_PASS'
