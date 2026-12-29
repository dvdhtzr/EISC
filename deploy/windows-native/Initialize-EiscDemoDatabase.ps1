<#
.SYNOPSIS
Creates the separate synthetic database that Demo Mode reads, and seeds DEMO-001.

.DESCRIPTION
Safe to run again: existing demo data is kept, and anything a newer version adds,
including database migrations, is filled in after a backup. Nothing is dropped, and the ordinary 'eisc' database is never
opened. Requires the .NET SDK.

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
    [string]$AdminUser = 'postgres',
    [string]$BlobRoot
)

$ErrorActionPreference = 'Stop'
Import-Module (Join-Path $PSScriptRoot 'EiscDatabase.psm1') -Force
Assert-EiscDatabaseName $Database
if (-not $BlobRoot) { $BlobRoot = Get-EiscBlobRoot $Database }
$repo = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$psql = Join-Path $PostgresBin 'psql.exe'
$connection = New-EiscConnection $PostgresBin $AdminUser $AdminPassword
$migrations = New-EiscMigrationScript
$initialize = Join-Path $PSScriptRoot 'Initialize-EiscPostgres.ps1'
$common = @{
    PostgresBin = $PostgresBin
    AdminPassword = $AdminPassword
    RuntimePassword = $RuntimePassword
    Database = $Database
    AdminUser = $AdminUser
    MigrationPath = $migrations
}

if ((Test-EiscDatabase $connection $Database) -and @(Get-EiscAppliedMigrations $connection $Database).Count -gt 0) {
    & (Join-Path $PSScriptRoot 'Update-EiscDatabase.ps1') -AdminPassword $AdminPassword -Database $Database -AdminUser $AdminUser `
        -MigrationPath $migrations -BlobRoot $BlobRoot -PostgresBin $PostgresBin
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
    # The application, not the seed, calculates the billing line. Its reviewed
    # eligibility can only be recorded afterwards, by the second preparation.
    $prepare = Join-Path $repo 'deploy\sql\prepare-demo-workspace.sql'
    & $psql -h 127.0.0.1 -U $AdminUser -d $Database -v ON_ERROR_STOP=1 -q -f $prepare
    if ($LASTEXITCODE -ne 0) { throw 'Demo workspace preparation failed.' }

    $env:ConnectionStrings__RuntimeDb = "Host=127.0.0.1;Port=5432;Database=$Database;Username=eisc_app;Password=$RuntimePassword;Pooling=false"
    Push-Location $repo
    try {
        dotnet run --project (Join-Path $repo 'src\EI.Api\EI.Api.csproj') --no-launch-profile -- --prepare-demo-billing
        if ($LASTEXITCODE -ne 0) { throw 'Demo billing preparation failed.' }
    }
    finally { Pop-Location }

    & $psql -h 127.0.0.1 -U $AdminUser -d $Database -v ON_ERROR_STOP=1 -q -f $prepare
    if ($LASTEXITCODE -ne 0) { throw 'Demo eligibility review failed.' }
}
finally {
    Remove-Item Env:PGPASSWORD, Env:ConnectionStrings__RuntimeDb -ErrorAction SilentlyContinue
}

Copy-EiscSeedBlobs $BlobRoot
& $initialize @common -AgencyId 'AGY-A'
Write-Output "EISC_DEMO_DATABASE_READY DATABASE=$Database"
