[CmdletBinding()]
param(
    [string]$RepositoryRoot = $PSScriptRoot
)

$ErrorActionPreference = 'Stop'

$adminSecure = Read-Host 'PostgreSQL postgres password' -AsSecureString
$runtimeSecure = Read-Host 'EISC runtime password' -AsSecureString

$admin = [System.Net.NetworkCredential]::new('', $adminSecure).Password
$runtime = [System.Net.NetworkCredential]::new('', $runtimeSecure).Password

try {
    $psql = 'C:\Program Files\PostgreSQL\16\bin\psql.exe'

    if (-not (Test-Path $psql)) {
        throw "PostgreSQL client not found: $psql"
    }

    $env:PGPASSWORD = $admin

    & $psql `
        -h 127.0.0.1 `
        -U postgres `
        -d postgres `
        -v ON_ERROR_STOP=1 `
        -c 'select current_user, version();'

    if ($LASTEXITCODE -ne 0) {
        throw 'PostgreSQL authentication or connectivity failed.'
    }

    & (Join-Path $RepositoryRoot 'tests\data\Invoke-IsolatedWindowsAcceptance.ps1') `
        -RepositoryRoot $RepositoryRoot `
        -AdminPassword $admin `
        -RuntimePassword $runtime

    if ($LASTEXITCODE -ne 0) {
        throw "Acceptance harness failed with exit code $LASTEXITCODE."
    }

    Write-Host 'EISC disposable M9 checkpoint completed.'
}
finally {
    Remove-Item Env:PGPASSWORD -ErrorAction SilentlyContinue
    Remove-Variable admin,runtime -ErrorAction SilentlyContinue
}