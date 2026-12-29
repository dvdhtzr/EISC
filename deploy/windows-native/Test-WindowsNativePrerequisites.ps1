[CmdletBinding()]
param(
    [string]$PostgresBin,
    [string]$BlobRoot
)

$ErrorActionPreference = 'Stop'
# Set here, not in param(): Windows PowerShell leaves $PSScriptRoot empty there
# when a script is started with -File.
if (-not $BlobRoot) { $BlobRoot = Join-Path $PSScriptRoot '..\..\data\blobs' }
$failures = [System.Collections.Generic.List[string]]::new()

if (-not (Get-Command dotnet.exe -ErrorAction SilentlyContinue)) {
    $failures.Add('dotnet.exe is not available on PATH.')
}

if ($PostgresBin) {
    $psqlPath = Join-Path $PostgresBin 'psql.exe'
} else {
    $psqlPath = (Get-Command psql.exe -ErrorAction SilentlyContinue).Source
}
if (-not $psqlPath -or -not (Test-Path -LiteralPath $psqlPath)) {
    $failures.Add('Native PostgreSQL psql.exe is not available; provide -PostgresBin.')
}

$migration = Join-Path $PSScriptRoot '..\local-runtime\database-migrations.sql'
if (-not (Test-Path -LiteralPath $migration)) {
    $failures.Add("Database migration is missing: $migration")
}

New-Item -ItemType Directory -Force -Path $BlobRoot | Out-Null
$probe = Join-Path $BlobRoot '.write-probe'
try {
    [IO.File]::WriteAllText($probe, 'eisc-windows-native-probe')
    if ((Get-Content -LiteralPath $probe -Raw) -ne 'eisc-windows-native-probe') {
        $failures.Add("Blob root failed read-after-write verification: $BlobRoot")
    }
} catch {
    $failures.Add("Blob root is not writable: $BlobRoot ($($_.Exception.Message))")
} finally {
    Remove-Item -LiteralPath $probe -Force -ErrorAction SilentlyContinue
}

if ($failures.Count -gt 0) {
    $failures | ForEach-Object { Write-Error $_ }
    exit 1
}

Write-Output 'WINDOWS_NATIVE_PREREQUISITES_PASS'
