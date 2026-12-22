<#
.SYNOPSIS
Creates the separate synthetic database that Demo Mode reads, and seeds DEMO-001.

.DESCRIPTION
Safe to run again: an already seeded demo database is kept as it is. Nothing is
dropped, and the ordinary 'eisc' database is never opened.

.PARAMETER RuntimePassword
Password of the shared eisc_app login. PostgreSQL logins are server-wide, so use
the existing password if eisc_app is already used by another EISC database.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)] [string]$PostgresBin,
    [Parameter(Mandatory = $true)] [string]$AdminPassword,
    [Parameter(Mandatory = $true)] [string]$RuntimePassword,
    [ValidatePattern('^eisc_demo(_[a-z0-9_]+)?$')] [string]$Database = 'eisc_demo',
    [string]$AdminUser = 'postgres'
)

$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$psql = Join-Path $PostgresBin 'psql.exe'
$initialize = Join-Path $PSScriptRoot 'Initialize-EiscPostgres.ps1'
$common = @{
    PostgresBin = $PostgresBin
    AdminPassword = $AdminPassword
    RuntimePassword = $RuntimePassword
    Database = $Database
    AdminUser = $AdminUser
}

# The seed requires an empty database, so the worker identity is added afterwards.
& $initialize @common -SkipWorkerIdentity

$env:PGPASSWORD = $AdminPassword
try {
    $agency = & $psql -h 127.0.0.1 -U $AdminUser -d $Database -tAc 'SELECT id FROM agency;'
    if ($LASTEXITCODE -ne 0) { throw 'Unable to read the demo database.' }
    if (-not $agency) {
        & $psql -h 127.0.0.1 -U $AdminUser -d $Database -v ON_ERROR_STOP=1 -q -f (Join-Path $repo 'tests\seed\DEMO-001.sql')
        if ($LASTEXITCODE -ne 0) { throw 'DEMO-001 seed failed.' }
    } elseif ($agency -ne 'AGY-A') {
        throw "Database $Database belongs to agency $agency, not the synthetic AGY-A. Use another -Database name."
    }
    & $psql -h 127.0.0.1 -U $AdminUser -d $Database -v ON_ERROR_STOP=1 -q -f (Join-Path $repo 'deploy\sql\activate-demo-coordinator.sql')
    if ($LASTEXITCODE -ne 0) { throw 'Demo coordinator activation failed.' }
}
finally {
    Remove-Item Env:PGPASSWORD -ErrorAction SilentlyContinue
}

& $initialize @common -AgencyId 'AGY-A'
Write-Output "EISC_DEMO_DATABASE_READY DATABASE=$Database"
