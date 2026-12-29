[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)] [string]$AdminPassword,
    [Parameter(Mandatory = $true)] [string]$RuntimePassword,
    [string]$RepositoryRoot
)

$ErrorActionPreference = 'Stop'
# Set here, not in param(): Windows PowerShell leaves $PSScriptRoot empty there
# when a script is started with -File.
if (-not $RepositoryRoot) { $RepositoryRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path }
$psql = Get-ChildItem 'C:\Program Files\PostgreSQL' -Filter psql.exe -Recurse | Select-Object -First 1
if (-not $psql) { throw 'psql.exe not found.' }
$pgBin = $psql.DirectoryName
$dropdb = Join-Path $pgBin 'dropdb.exe'
$createdb = Join-Path $pgBin 'createdb.exe'
$database = "eisc_accept_$([Guid]::NewGuid().ToString('N').Substring(0, 12))"
$env:PGPASSWORD = $AdminPassword

try {
    & $createdb -h 127.0.0.1 -U postgres $database
    if ($LASTEXITCODE -ne 0) { throw 'Temporary acceptance database creation failed.' }

    $migrationPath = Join-Path $RepositoryRoot 'deploy\local-runtime\database-migrations.sql'
    $migrationSql = [IO.File]::ReadAllText($migrationPath)
    if ($migrationSql.Length -gt 0 -and $migrationSql[0] -eq [char]0xFEFF) {
        $migrationSql = $migrationSql.Substring(1)
    }
    $migrationSql | & $psql.FullName -h 127.0.0.1 -U postgres -d $database -v ON_ERROR_STOP=1
    if ($LASTEXITCODE -ne 0) { throw 'Temporary acceptance migrations failed.' }

    $init = Join-Path $RepositoryRoot 'deploy\windows-native\Initialize-EiscPostgres.ps1'
    & $init -PostgresBin $pgBin -AdminPassword $AdminPassword -RuntimePassword $RuntimePassword -Database $database -SkipWorkerIdentity

    & $psql.FullName -h 127.0.0.1 -U postgres -d $database -v ON_ERROR_STOP=1 -f (Join-Path $RepositoryRoot 'tests\seed\DEMO-001.sql')
    if ($LASTEXITCODE -ne 0) { throw 'Temporary acceptance seed failed.' }

    & $init -PostgresBin $pgBin -AdminPassword $AdminPassword -RuntimePassword $RuntimePassword -Database $database -AgencyId 'AGY-A'

    $env:EISC_ACCEPTANCE_DATABASE = $database
    $env:EISC_NATIVE_BLOBS = '1'
    $env:EISC_M2_BLOB_KEY = 'native-local-test'
    $env:EISC_M2_BLOB_SECRET = 'native-local-test'
    $env:EISC_M2_DB_PASSWORD = $AdminPassword
    $env:EISC_RUNTIME_DB_PASSWORD = $RuntimePassword
    dotnet run --project (Join-Path $RepositoryRoot 'src\EI.Tests.Persistence\EI.Tests.Persistence.csproj') --no-restore -- --m6d-native-matrix
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}
finally {
    Remove-Item Env:EISC_ACCEPTANCE_DATABASE,Env:EISC_NATIVE_BLOBS,Env:EISC_M2_BLOB_KEY,Env:EISC_M2_BLOB_SECRET,Env:EISC_M2_DB_PASSWORD,Env:EISC_RUNTIME_DB_PASSWORD -ErrorAction SilentlyContinue
    & $dropdb -h 127.0.0.1 -U postgres --if-exists $database | Out-Null
    Remove-Item Env:PGPASSWORD -ErrorAction SilentlyContinue
}
