# Shared by the database lifecycle scripts in this directory.
$ErrorActionPreference = 'Stop'
$script:Repo = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$script:SeedAgency = 'AGY-A'

# Only the separate synthetic demo databases may be reset or cleaned.
function Assert-EiscDisposableDatabase([string]$Database) {
    if ($Database -cnotmatch '^eisc_demo(_[a-z0-9_]+)?$') {
        throw "Refused: $Database is not a disposable demo database (eisc_demo or eisc_demo_*)."
    }
}

# The name alone is not enough: a live database could have been renamed.
function Assert-EiscNotLive($Connection, [string]$Database) {
    if ((Get-EiscDatabaseProfile $Connection $Database) -eq 'live') { throw "Refused: $Database is labelled as live data." }
}

function Assert-EiscDatabaseName([string]$Database) {
    if ($Database -cnotmatch '^[a-z_][a-z0-9_]{0,40}$' -or $Database -in @('postgres', 'template0', 'template1')) {
        throw "Database name is not allowed: $Database"
    }
}

# Each database has its own blob folder, so that cleaning one database can
# never remove a file that belongs to another.
function Get-EiscBlobRoot([string]$Database) {
    $name = if ($Database -eq 'eisc') { 'blobs' } else { "blobs-$Database" }
    return Join-Path (Join-Path $script:Repo 'data') $name
}

function Find-EiscPostgresBin([string]$PostgresBin) {
    if ($PostgresBin) { return $PostgresBin }
    $found = Get-ChildItem 'C:\Program Files\PostgreSQL' -Filter psql.exe -Recurse -ErrorAction SilentlyContinue |
        Select-Object -First 1
    if (-not $found) { throw 'PostgreSQL was not found under C:\Program Files\PostgreSQL. Supply -PostgresBin.' }
    return $found.DirectoryName
}

function New-EiscConnection([string]$PostgresBin, [string]$AdminUser, [string]$AdminPassword) {
    if ([string]::IsNullOrWhiteSpace($AdminPassword)) { throw 'PostgreSQL administrator password was empty.' }
    return [pscustomobject]@{
        Bin = Find-EiscPostgresBin $PostgresBin; User = $AdminUser; Password = $AdminPassword
    }
}

# Runs one PostgreSQL program and returns its output. The password is passed
# only through the environment, never on a command line.
function Invoke-EiscPostgres($Connection, [string]$Program, [string[]]$Arguments) {
    $path = Join-Path $Connection.Bin "$Program.exe"
    if (-not (Test-Path -LiteralPath $path)) { $path = Join-Path $Connection.Bin $Program }
    if (-not (Test-Path -LiteralPath $path)) { throw "$Program was not found in $($Connection.Bin)." }

    $previous = @($env:PGPASSWORD, $env:PGCLIENTENCODING, $env:PGOPTIONS)
    $env:PGPASSWORD = $Connection.Password
    $env:PGCLIENTENCODING = 'UTF8'
    $env:PGOPTIONS = '-c client_min_messages=warning'
    try {
        $output = & $path '-h' '127.0.0.1' '-U' $Connection.User @Arguments
        if ($LASTEXITCODE -ne 0) { throw "$Program failed with exit code $LASTEXITCODE." }
        return $output
    }
    finally { $env:PGPASSWORD, $env:PGCLIENTENCODING, $env:PGOPTIONS = $previous }
}

# Uses a file because Windows PowerShell drops the double quotes in an argument.
function Invoke-EiscSql($Connection, [string]$Database, [string]$Sql) {
    $file = [IO.Path]::GetTempFileName()
    try {
        [IO.File]::WriteAllText($file, $Sql)
        return Invoke-EiscPostgres $Connection 'psql' @('-d', $Database, '-X', '-q', '-v', 'ON_ERROR_STOP=1', '-tA', '-f', $file)
    }
    finally { Remove-Item -LiteralPath $file -Force }
}

function Invoke-EiscSqlFile($Connection, [string]$Database, [string]$Path) {
    Invoke-EiscPostgres $Connection 'psql' @('-d', $Database, '-X', '-q', '-v', 'ON_ERROR_STOP=1', '-f', $Path) | Out-Null
}

function Test-EiscDatabase($Connection, [string]$Database) {
    return (Invoke-EiscSql $Connection 'postgres' "SELECT 1 FROM pg_database WHERE datname='$Database';") -eq '1'
}

# The permanent label inside the database: demo, test, live or unclassified.
# Databases without the label's table are older than it, so nothing was labelled.
function Get-EiscDatabaseProfile($Connection, [string]$Database) {
    if ((Invoke-EiscSql $Connection $Database "SELECT to_regclass('public.database_profile') IS NOT NULL;") -ne 't') { return 'unclassified' }
    $label = Invoke-EiscSql $Connection $Database 'SELECT profile FROM database_profile;'
    if ($label) { return "$label" }
    return 'unclassified'
}

# Migrations in this checkout, oldest first.
function Get-EiscMigrations {
    $folder = Join-Path (Join-Path (Join-Path $script:Repo 'src') 'EI.Data') 'Migrations'
    return @(Get-ChildItem -LiteralPath $folder -Filter *.cs |
        Select-String -Pattern '\[Migration\("([^"]+)"\)\]' |
        ForEach-Object { $_.Matches[0].Groups[1].Value } | Sort-Object -Unique)
}

function Get-EiscAppliedMigrations($Connection, [string]$Database) {
    if ((Invoke-EiscSql $Connection $Database "SELECT to_regclass('public.`"__EFMigrationsHistory`"') IS NOT NULL;") -ne 't') {
        return @()
    }
    return @(Invoke-EiscSql $Connection $Database 'SELECT "MigrationId" FROM "__EFMigrationsHistory" ORDER BY 1;')
}

# Writes a script that applies only the migrations a database is missing.
function New-EiscMigrationScript {
    $path = Join-Path (Join-Path (Join-Path $script:Repo 'deploy') 'local-runtime') 'database-update.sql'
    New-Item -ItemType Directory -Force -Path (Split-Path $path) | Out-Null
    $project = Join-Path (Join-Path $script:Repo 'src') 'EI.Data'
    Push-Location $script:Repo
    try {
        dotnet tool restore | Out-Null
        if ($LASTEXITCODE -ne 0) { throw 'The repository .NET tools could not be restored.' }
        dotnet ef migrations script --idempotent --project $project --startup-project $project --output $path | Out-Null
        if ($LASTEXITCODE -ne 0) { throw 'The migration script could not be generated.' }
    }
    finally { Pop-Location }
    return $path
}

# Compares recorded blobs with the files on disk by size and SHA-256.
# The disposals carried out, beside the blob folder. Restores keep the newest entries, so a restored older backup
# can show which disposals it does not hold. The application uses the same path.
function Get-EiscDisposalRegisterPath([string]$BlobRoot) {
    return ([IO.Path]::GetFullPath($BlobRoot)).TrimEnd('\', '/') + '-disposal-register.jsonl'
}

function Read-EiscDisposalRegister([string]$Path) {
    if (-not (Test-Path -LiteralPath $Path)) { return @() }
    return @(Get-Content -LiteralPath $Path | Where-Object { $_.Trim() } | ForEach-Object { $_ | ConvertFrom-Json })
}

# Adds the entries of another register that this one lacks. Nothing is removed.
function Merge-EiscDisposalRegister([string]$From, [string]$To) {
    $known = @{}
    foreach ($entry in Read-EiscDisposalRegister $To) { $known[$entry.id] = $true }
    $added = 0
    foreach ($line in @(if (Test-Path -LiteralPath $From) { Get-Content -LiteralPath $From })) {
        if (-not $line.Trim()) { continue }
        $entry = $line | ConvertFrom-Json
        if ($known.ContainsKey($entry.id)) { continue }
        Add-Content -LiteralPath $To -Value $line -Encoding ascii
        $known[$entry.id] = $true; $added++
    }
    return $added
}

# The cases whose disposal the register names but the database does not hold, as after a restore of an older backup.
function Get-EiscOutstandingDisposals($Connection, [string]$Database, [string]$BlobRoot) {
    $entries = @(Read-EiscDisposalRegister (Get-EiscDisposalRegisterPath $BlobRoot))
    if ($entries.Count -eq 0) { return @() }
    $agency = Invoke-EiscSql $Connection $Database 'SELECT id FROM agency;'
    $done = @{}
    if ((Invoke-EiscSql $Connection $Database "SELECT to_regclass('public.disposal_record') IS NOT NULL;") -eq 't') {
        foreach ($case in @(Invoke-EiscSql $Connection $Database 'SELECT case_id FROM disposal_record;')) { if ($case) { $done[$case] = $true } }
    }
    return @($entries | Where-Object { $_.agencyId -eq $agency -and -not $done.ContainsKey($_.caseId) } |
        ForEach-Object { $_.caseId } | Sort-Object -Unique)
}

function Get-EiscBlobReport($Connection, [string]$Database, [string]$BlobRoot) {
    $expected = @{}
    $missing = @(); $damaged = @(); $orphaned = @(); $verified = 0

    # A disposal removes these files on purpose. One that is back, such as after a restore, is listed.
    $disposed = @{}; $disposedPresent = @()
    if ((Invoke-EiscSql $Connection $Database "SELECT to_regclass('public.disposal_record') IS NOT NULL;") -eq 't') {
        foreach ($row in @(Invoke-EiscSql $Connection $Database @'
SELECT DISTINCT f->>'bucket'||'/'||(f->>'sha256') FROM disposal_record d CROSS JOIN LATERAL jsonb_array_elements(d.files) f;
'@)) {
            if (-not $row) { continue }
            $disposed[$row] = $true
            $bucket, $hash = $row -split '/'
            if (Test-Path -LiteralPath (Join-Path (Join-Path $BlobRoot $bucket) $hash)) { $disposedPresent += $row }
        }
    }

    # Reviewer exports are recorded by their own receipts. Receipts from before the
    # reviewer export have no size, so only their name and hash are compared.
    foreach ($row in @(Invoke-EiscSql $Connection $Database @'
SELECT DISTINCT bucket||'/'||hash||'/'||length_bytes FROM blob
UNION SELECT 'exports/'||f.hash||'/'||coalesce(f.bytes,'')
FROM (SELECT to_jsonb(x) r FROM audit_export_receipt x) e
CROSS JOIN LATERAL (VALUES (r->>'jsonl_blob_sha256',r->>'records_bytes'),
    (r->>'manifest_blob_sha256',r->>'manifest_bytes')) f(hash,bytes)
UNION SELECT concat_ws('/',f->>'bucket',f->>'sha256',f->>'bytes')
FROM (SELECT to_jsonb(x)->'packet_files' files FROM audit_export_receipt x) e
CROSS JOIN LATERAL jsonb_array_elements(CASE jsonb_typeof(files) WHEN 'array' THEN files ELSE '[]' END) f;
'@)) {
        if (-not $row) { continue }
        $bucket, $hash, $length = $row -split '/'
        if ($disposed.ContainsKey("$bucket/$hash")) { continue }
        $expected["$bucket/$hash"] = $true
        $file = Join-Path (Join-Path $BlobRoot $bucket) $hash
        if (-not (Test-Path -LiteralPath $file)) { $missing += "$bucket/$hash" }
        elseif (($length -and (Get-Item -LiteralPath $file).Length -ne [long]$length) -or
            (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash -ne $hash) { $damaged += "$bucket/$hash" }
        else { $verified++ }
    }

    foreach ($bucket in @('originals', 'exports', 'corpus', 'backups')) {
        $folder = Join-Path $BlobRoot $bucket
        if (Test-Path -LiteralPath $folder) {
            foreach ($file in Get-ChildItem -LiteralPath $folder -File -Force) {
                if (-not $expected.ContainsKey("$bucket/$($file.Name)") -and -not $disposed.ContainsKey("$bucket/$($file.Name)")) {
                    $orphaned += "$bucket/$($file.Name)"
                }
            }
        }
    }

    return [pscustomobject]@{
        root = $BlobRoot; recorded = $expected.Count; verified = $verified
        missing = $missing; damaged = $damaged; orphaned = $orphaned; disposedPresent = $disposedPresent
    }
}

# Moves unrecorded files aside instead of deleting them.
function Move-EiscOrphanBlobs($Connection, [string]$Database, [string]$BlobRoot, [string]$Destination) {
    $orphaned = @((Get-EiscBlobReport $Connection $Database $BlobRoot).orphaned)
    foreach ($item in $orphaned) {
        $bucket, $name = $item -split '/'
        $target = Join-Path $Destination $bucket
        New-Item -ItemType Directory -Force -Path $target | Out-Null
        Move-Item -LiteralPath (Join-Path (Join-Path $BlobRoot $bucket) $name) -Destination $target
    }
    return $orphaned.Count
}

function Copy-EiscSeedBlobs([string]$BlobRoot) {
    $target = Join-Path $BlobRoot 'originals'
    New-Item -ItemType Directory -Force -Path $target | Out-Null
    $source = Join-Path (Join-Path (Join-Path $script:Repo 'tests') 'seed') 'blobs'
    foreach ($file in Get-ChildItem -LiteralPath $source -File) {
        $hash = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
        Copy-Item -LiteralPath $file.FullName -Destination (Join-Path $target $hash) -Force
    }
}

# Replaces $Database with an already complete $Replacement. The old database
# is dropped only at this point.
function Switch-EiscDatabase($Connection, [string]$Database, [string]$Replacement) {
    if (Test-EiscDatabase $Connection $Database) {
        Invoke-EiscPostgres $Connection 'dropdb' @('--force', $Database) | Out-Null
    }
    Invoke-EiscSql $Connection 'postgres' "SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE datname='$Replacement';" | Out-Null
    Invoke-EiscSql $Connection 'postgres' "ALTER DATABASE $Replacement RENAME TO $Database;" | Out-Null
}

# Records who did what in a file outside the database, because a reset or
# restore replaces the audit history inside it.
function Invoke-EiscLifecycleAction([string]$Action, [string]$Database, [scriptblock]$Work) {
    $log = Join-Path (Join-Path $PSScriptRoot 'backups') 'lifecycle-audit.jsonl'
    New-Item -ItemType Directory -Force -Path (Split-Path $log) | Out-Null
    $id = [Guid]::NewGuid().ToString('N')

    function Write-Entry([string]$Outcome, [string]$Detail) {
        $entry = [ordered]@{
            at = [DateTime]::UtcNow.ToString('o'); id = $id; action = $Action; database = $Database
            outcome = $Outcome; user = [Environment]::UserName; computer = [Environment]::MachineName; detail = $Detail
        }
        [IO.File]::AppendAllText($log, ($entry | ConvertTo-Json -Compress) + "`n")
    }

    Write-Entry 'started' ''
    try {
        $detail = & $Work | Select-Object -Last 1
        Write-Entry 'completed' "$detail"
        return "$detail"
    }
    catch {
        Write-Entry 'failed' $_.Exception.Message
        throw
    }
}

Export-ModuleMember -Function *-Eisc*
