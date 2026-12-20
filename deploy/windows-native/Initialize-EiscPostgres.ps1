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
    $bootstrap = @'
DO $$
BEGIN
  IF NOT EXISTS (SELECT FROM pg_roles WHERE rolname = :'runtime_user') THEN
    EXECUTE format('CREATE ROLE %I LOGIN NOSUPERUSER NOBYPASSRLS NOCREATEDB NOCREATEROLE PASSWORD %L', :'runtime_user', :'runtime_password');
  ELSE
    EXECUTE format('ALTER ROLE %I WITH LOGIN NOSUPERUSER NOBYPASSRLS NOCREATEDB NOCREATEROLE PASSWORD %L', :'runtime_user', :'runtime_password');
  END IF;
END
$$;
'@
    & $psql -h 127.0.0.1 -U $AdminUser -d postgres -v ON_ERROR_STOP=1 -c "CREATE DATABASE $Database;" 2>$null
    if ($LASTEXITCODE -ne 0) {
        & $psql -h 127.0.0.1 -U $AdminUser -d postgres -v ON_ERROR_STOP=1 -c "SELECT 1 FROM pg_database WHERE datname = '$Database';" | Out-Null
        if ($LASTEXITCODE -ne 0) { throw "Unable to create or find database $Database" }
    }
    $bootstrap | & $psql -h 127.0.0.1 -U $AdminUser -d $Database -v ON_ERROR_STOP=1 -v "runtime_user=$RuntimeUser" -v "runtime_password=$RuntimePassword"
    if ($LASTEXITCODE -ne 0) { throw 'Runtime role provisioning failed.' }
    & $psql -h 127.0.0.1 -U $AdminUser -d $Database -v ON_ERROR_STOP=1 -f $MigrationPath
    if ($LASTEXITCODE -ne 0) { throw 'EISC database migration failed.' }
}
finally {
    Remove-Item Env:PGPASSWORD -ErrorAction SilentlyContinue
}

Write-Output 'WINDOWS_NATIVE_POSTGRES_INITIALIZATION_PASS'
