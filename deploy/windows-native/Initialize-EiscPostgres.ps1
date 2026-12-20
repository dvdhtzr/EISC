[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)] [string]$PostgresBin,
    [Parameter(Mandatory = $true)] [string]$AdminPassword,
    [Parameter(Mandatory = $true)] [string]$RuntimePassword,
    [string]$Database = 'eisc',
    [string]$AdminUser = 'postgres',
    [string]$RuntimeUser = 'eisc_app',
    [string]$MigrationPath = (Join-Path $PSScriptRoot '..\local-runtime\database-migrations.sql')
)

$ErrorActionPreference = 'Stop'
$identifierPattern = '^[a-z_][a-z0-9_]*$'
foreach ($identifier in @($Database, $AdminUser, $RuntimeUser)) {
    if ($identifier -notmatch $identifierPattern) {
        throw "PostgreSQL identifier is not allowed: $identifier"
    }
}
$psql = Join-Path $PostgresBin 'psql.exe'
if (-not (Test-Path -LiteralPath $psql)) {
    throw "Native PostgreSQL psql.exe was not found: $psql"
}
if (-not (Test-Path -LiteralPath $MigrationPath)) {
    throw "Migration file was not found: $MigrationPath"
}

$env:PGPASSWORD = $AdminPassword
try {
    if ([string]::IsNullOrWhiteSpace($AdminPassword)) { throw 'PostgreSQL administrator password was empty.' }
    if ([string]::IsNullOrWhiteSpace($RuntimePassword)) { throw 'EISC runtime database password was empty.' }
    $sqlPassword = ([string]$RuntimePassword).Replace("'", "''")
    $databaseExists = & $psql -h 127.0.0.1 -U $AdminUser -d postgres -tAc "SELECT 1 FROM pg_database WHERE datname = '$Database';"
    if ($LASTEXITCODE -ne 0) {
        throw "Unable to query PostgreSQL for database $Database"
    }
    if ($databaseExists -notcontains '1') {
        & $psql -h 127.0.0.1 -U $AdminUser -d postgres -v ON_ERROR_STOP=1 -c "CREATE DATABASE $Database;"
        if ($LASTEXITCODE -ne 0) { throw "Unable to create database $Database" }
    }
    $roleExists = & $psql -h 127.0.0.1 -U $AdminUser -d $Database -tAc "SELECT 1 FROM pg_roles WHERE rolname = '$RuntimeUser';"
    if ($LASTEXITCODE -ne 0) { throw 'Unable to query PostgreSQL roles.' }
    if ($roleExists -contains '1') {
        & $psql -h 127.0.0.1 -U $AdminUser -d $Database -v ON_ERROR_STOP=1 -c "ALTER ROLE $RuntimeUser WITH LOGIN NOSUPERUSER NOBYPASSRLS NOCREATEDB NOCREATEROLE PASSWORD '$sqlPassword';"
    } else {
        & $psql -h 127.0.0.1 -U $AdminUser -d $Database -v ON_ERROR_STOP=1 -c "CREATE ROLE $RuntimeUser LOGIN NOSUPERUSER NOBYPASSRLS NOCREATEDB NOCREATEROLE PASSWORD '$sqlPassword';"
    }
    if ($LASTEXITCODE -ne 0) { throw 'Runtime role provisioning failed.' }
    $migrationSql = [IO.File]::ReadAllText($MigrationPath)
    if ($migrationSql.Length -gt 0 -and $migrationSql[0] -eq [char]0xFEFF) {
        $migrationSql = $migrationSql.Substring(1)
    }
    $migrationSql | & $psql -h 127.0.0.1 -U $AdminUser -d $Database -v ON_ERROR_STOP=1
    if ($LASTEXITCODE -ne 0) { throw 'EISC database migration failed.' }
}
finally {
    Remove-Item Env:PGPASSWORD -ErrorAction SilentlyContinue
}

Write-Output 'WINDOWS_NATIVE_POSTGRES_INITIALIZATION_PASS'
