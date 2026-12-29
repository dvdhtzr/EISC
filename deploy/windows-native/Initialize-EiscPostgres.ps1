[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)] [string]$PostgresBin,
    [Parameter(Mandatory = $true)] [string]$AdminPassword,
    [Parameter(Mandatory = $true)] [string]$RuntimePassword,
    [string]$Database = 'eisc',
    [string]$AdminUser = 'postgres',
    [string]$RuntimeUser = 'eisc_app',
    [string]$RuntimeGroup = 'eisc_runtime',
    [string]$AgencyId = 'EISC-LOCAL',
    [string]$WorkerActorId = 'LOCAL-WORKER-001',
    [switch]$SkipWorkerIdentity,
    [string]$MigrationPath
)

$ErrorActionPreference = 'Stop'
# Set here, not in param(): Windows PowerShell leaves $PSScriptRoot empty there
# when a script is started with -File.
if (-not $MigrationPath) { $MigrationPath = Join-Path $PSScriptRoot '..\local-runtime\database-migrations.sql' }
$identifierPattern = '^[a-z_][a-z0-9_]*$'
foreach ($identifier in @($Database, $AdminUser, $RuntimeUser, $RuntimeGroup)) {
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
    $migrationTable = & $psql -h 127.0.0.1 -U $AdminUser -d $Database -tAc "SELECT 1 FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace WHERE n.nspname = 'public' AND c.relname = '__EFMigrationsHistory';"
    if ($LASTEXITCODE -ne 0 -or $migrationTable -notcontains '1') {
        $migrationSql = [IO.File]::ReadAllText($MigrationPath)
        if ($migrationSql.Length -gt 0 -and $migrationSql[0] -eq [char]0xFEFF) {
            $migrationSql = $migrationSql.Substring(1)
        }
        $migrationSql | & $psql -h 127.0.0.1 -U $AdminUser -d $Database -v ON_ERROR_STOP=1
        if ($LASTEXITCODE -ne 0) { throw 'EISC database migration failed.' }
    }
    $groupExists = & $psql -h 127.0.0.1 -U $AdminUser -d $Database -tAc "SELECT 1 FROM pg_roles WHERE rolname = '$RuntimeGroup';"
    if ($LASTEXITCODE -ne 0) { throw 'Unable to query PostgreSQL runtime group.' }
    if ($groupExists -notcontains '1') {
        & $psql -h 127.0.0.1 -U $AdminUser -d $Database -v ON_ERROR_STOP=1 -c "CREATE ROLE $RuntimeGroup NOLOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS;"
    } else {
        & $psql -h 127.0.0.1 -U $AdminUser -d $Database -v ON_ERROR_STOP=1 -c "ALTER ROLE $RuntimeGroup NOLOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS;"
    }
    if ($LASTEXITCODE -ne 0) { throw 'Runtime group provisioning failed.' }
    & $psql -h 127.0.0.1 -U $AdminUser -d $Database -v ON_ERROR_STOP=1 -c "GRANT $RuntimeGroup TO $RuntimeUser;"
    if ($LASTEXITCODE -ne 0) { throw 'Runtime group membership provisioning failed.' }
    $grantPath = Join-Path $PSScriptRoot '..\sql\provision-runtime-role.sql'
    if (-not (Test-Path -LiteralPath $grantPath)) { throw "Runtime grant file was not found: $grantPath" }
    & $psql -h 127.0.0.1 -U $AdminUser -d $Database -v ON_ERROR_STOP=1 -f $grantPath
    if ($LASTEXITCODE -ne 0) { throw 'Runtime grant provisioning failed.' }
    if (-not $SkipWorkerIdentity) {
        $workerPersonId = "$WorkerActorId-PERSON"
        $workerSql = "INSERT INTO agency (id, agency_id, name, iana_tz, singleton, created_by, created_at) VALUES ('$AgencyId', '$AgencyId', 'EISC local agency', 'America/New_York', true, 'WINDOWS-NATIVE', clock_timestamp()) ON CONFLICT (id) DO NOTHING; INSERT INTO person (agency_id, id, kind, verified_identity, display_name, created_by, created_at) VALUES ('$AgencyId', '$workerPersonId', 'staff', true, 'EISC workflow worker', 'WINDOWS-NATIVE', clock_timestamp()) ON CONFLICT (agency_id, id) DO NOTHING; INSERT INTO user_account (agency_id, id, person_id, username, roles, disabled_at, created_by, created_at) VALUES ('$AgencyId', '$WorkerActorId', '$workerPersonId', 'eisc-native-worker', ARRAY['workflow_worker'], clock_timestamp(), 'WINDOWS-NATIVE', clock_timestamp()) ON CONFLICT (agency_id, id) DO NOTHING;"
        & $psql -h 127.0.0.1 -U $AdminUser -d $Database -v ON_ERROR_STOP=1 -c $workerSql
        if ($LASTEXITCODE -ne 0) { throw 'Worker system identity provisioning failed.' }
    }
    $migrationTable = & $psql -h 127.0.0.1 -U $AdminUser -d $Database -tAc "SELECT 1 FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace WHERE n.nspname = 'public' AND c.relname = '__EFMigrationsHistory';"
    if ($LASTEXITCODE -ne 0 -or $migrationTable -notcontains '1') {
        $migrationSql = [IO.File]::ReadAllText($MigrationPath)
        if ($migrationSql.Length -gt 0 -and $migrationSql[0] -eq [char]0xFEFF) {
            $migrationSql = $migrationSql.Substring(1)
        }
        $migrationSql | & $psql -h 127.0.0.1 -U $AdminUser -d $Database -v ON_ERROR_STOP=1
        if ($LASTEXITCODE -ne 0) { throw 'EISC database migration failed.' }
    }
}
finally {
    Remove-Item Env:PGPASSWORD -ErrorAction SilentlyContinue
}

Write-Output 'WINDOWS_NATIVE_POSTGRES_INITIALIZATION_PASS'
