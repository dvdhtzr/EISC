<#
.SYNOPSIS
Proves update, backup, reset, restore and consistency checks on a disposable
demo database, then opens its queue through the API.

.DESCRIPTION
Creates its own eisc_demo_accept_* database and blob folder and removes them
afterwards. Sets the shared eisc_app password to -RuntimePassword, as the
other acceptance script does. Requires the .NET SDK.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)] [string]$AdminPassword,
    [Parameter(Mandatory = $true)] [string]$RuntimePassword,
    [string]$PostgresBin
)

$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$scripts = Join-Path (Join-Path $repo 'deploy') 'windows-native'
Import-Module (Join-Path $scripts 'EiscDatabase.psm1') -Force

$database = "eisc_demo_accept_$([Guid]::NewGuid().ToString('N').Substring(0, 8))"
$ordinary = $database -replace '^eisc_demo_accept', 'eisc_profile'
$work = Join-Path ([IO.Path]::GetTempPath()) $database
$blobs = Join-Path $work 'blobs'
$originals = Join-Path $blobs 'originals'
$connection = New-EiscConnection $PostgresBin 'postgres' $AdminPassword
$admin = @{ AdminPassword = $AdminPassword; Database = $database; PostgresBin = $connection.Bin; BlobRoot = $blobs }
$folders = @{ BackupRoot = (Join-Path $work 'backups'); RuntimeDirectory = (Join-Path $work 'runtime') }

function Assert-That([bool]$Condition, [string]$Message) { if (-not $Condition) { throw "FAILED: $Message" } }
function Assert-Refused([scriptblock]$Action, [string]$Pattern) {
    try { & $Action | Out-Null } catch {
        Assert-That ($_.Exception.Message -match $Pattern) "Unexpected refusal: $($_.Exception.Message)"
        return
    }
    throw "FAILED: expected a refusal matching '$Pattern'."
}
function Get-Status { & (Join-Path $scripts 'Get-EiscDatabaseStatus.ps1') @admin | Out-String | ConvertFrom-Json }
function Get-Marker { Invoke-EiscSql $connection $database "SELECT count(*) FROM blob WHERE id='LIFECYCLE-MARKER';" }

# Windows PowerShell leaves $PSScriptRoot empty in param() defaults when a script
# is started with -File, so no script may use it there.
foreach ($script in Get-ChildItem -LiteralPath $scripts, (Join-Path $repo 'tests') -Filter *.ps1 -Recurse) {
    $syntax = [Management.Automation.Language.Parser]::ParseFile($script.FullName, [ref]$null, [ref]$null)
    if (-not $syntax.ParamBlock) { continue }
    $defaults = @($syntax.ParamBlock.Parameters | Where-Object { "$($_.DefaultValue)" -match 'PSScriptRoot' })
    Assert-That ($defaults.Count -eq 0) "$($script.Name) uses PSScriptRoot in a parameter default."
}
$powershell = if ($PSVersionTable.PSEdition -eq 'Core') { 'pwsh' } else { 'powershell' }
$started = & $powershell -NoProfile -File (Join-Path $scripts 'Get-EiscRuntimeStatus.ps1') | Out-String
Assert-That ($LASTEXITCODE -eq 0 -and $started -match 'blob_root') 'A script did not start with -File.'
Write-Output 'M11_SCRIPT_START_PASS'

try {
    & (Join-Path $scripts 'Initialize-EiscDemoDatabase.ps1') -PostgresBin $connection.Bin -AdminPassword $AdminPassword `
        -RuntimePassword $RuntimePassword -Database $database -BlobRoot $blobs | Out-Null
    $status = Get-Status
    Assert-That ($status.consistent -and $status.demoSeed -and $status.blobs.verified -eq 7) 'A new demo database is not consistent.'

    # Work that a reset must remove and a restore must bring back.
    $file = Join-Path $work 'marker.txt'
    [IO.File]::WriteAllText($file, 'lifecycle marker')
    $hash = (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash.ToLowerInvariant()
    Copy-Item -LiteralPath $file -Destination (Join-Path $originals $hash)
    Invoke-EiscSql $connection $database "INSERT INTO blob(agency_id,id,bucket,hash,length_bytes,content_type,created_by,created_at) VALUES('AGY-A','LIFECYCLE-MARKER','originals','$hash',16,'text/plain','TEST',clock_timestamp());" | Out-Null
    Assert-That (Get-Status).consistent 'The marker blob was not verified.'
    $backup = (& (Join-Path $scripts 'Backup-EiscRuntime.ps1') @admin -BackupRoot $folders.BackupRoot) -replace '^.* PATH=', ''

    Assert-That ($status.profile -eq 'demo') 'The demo database is not labelled as demo.'
    $label = Join-Path $scripts 'Set-EiscDatabaseProfile.ps1'
    Assert-Refused { & $label -AdminPassword x -Database $database -DatabaseProfile live -Confirmation 'LABEL' } 'Supply -Confirmation'
    Assert-Refused { & $label -AdminPassword x -Database $database -DatabaseProfile live -Confirmation "LABEL $database live" } 'reserved'
    Assert-Refused { & (Join-Path $scripts 'Start-EiscApi.ps1') -RuntimePassword x -Database $database } 'demo database'

    $reset = Join-Path $scripts 'Reset-EiscDemoDatabase.ps1'
    Assert-Refused { & $reset -AdminPassword x -RuntimePassword x -Database 'eisc' -Confirmation 'RESET eisc' } 'not a disposable'
    Assert-Refused { & $reset @admin @folders -RuntimePassword $RuntimePassword -Confirmation 'RESET eisc_demo' } 'Supply -Confirmation'
    Assert-That ((Get-Marker) -eq '1') 'A refused reset changed the database.'
    & $reset @admin @folders -RuntimePassword $RuntimePassword -Confirmation "RESET $database" | Out-Null
    $status = Get-Status
    Assert-That ((Get-Marker) -eq '0' -and $status.consistent -and $status.demoSeed) 'Reset did not rebuild the database.'
    Assert-That ($status.blobs.orphaned.Count -eq 0 -and -not (Test-Path -LiteralPath (Join-Path $originals $hash))) 'Reset left orphaned blobs.'

    $restore = Join-Path $scripts 'Restore-EiscRuntime.ps1'
    Assert-Refused { & $restore @admin @folders -BackupPath $backup } 'ConfirmDestructiveRestore'
    & $restore @admin @folders -BackupPath $backup -ConfirmDestructiveRestore | Out-Null
    Assert-That ((Get-Marker) -eq '1' -and (Get-Status).consistent) 'Restore did not bring the backup back.'

    [IO.File]::WriteAllText((Join-Path $originals $hash), 'damaged marker!!')
    $status = Get-Status
    Assert-That (-not $status.consistent -and $status.blobs.damaged.Count -eq 1) 'A damaged blob was not detected.'
    Remove-Item -LiteralPath (Join-Path $originals $hash)
    Assert-That ((Get-Status).blobs.missing.Count -eq 1) 'A missing blob was not detected.'

    # A damaged backup is refused before anything changes.
    $broken = Join-Path $work 'broken'
    Copy-Item -LiteralPath $backup -Destination $broken -Recurse
    [IO.File]::AppendAllText((Join-Path $broken "$database.dump"), 'x')
    Assert-Refused { & $restore @admin @folders -BackupPath $broken -ConfirmDestructiveRestore } 'checksum'
    Assert-That ((Get-Marker) -eq '1') 'A refused restore changed the database.'
    & $restore @admin @folders -BackupPath $backup -ConfirmDestructiveRestore | Out-Null
    Assert-That (Get-Status).consistent 'Restore did not repair the missing blob.'

    # Updating a current database changes nothing and can be repeated.
    $update = & (Join-Path $scripts 'Update-EiscDatabase.ps1') @admin @folders
    Assert-That ("$update" -match 'APPLIED=0' -and (Get-Status).consistent) 'Repeating the update changed the database.'
    Write-Output 'M11_DATABASE_LIFECYCLE_PASS'

    # Reopen the queue on a freshly reset database.
    & $reset @admin @folders -RuntimePassword $RuntimePassword -Confirmation "RESET $database" | Out-Null
    $key = Join-Path $work 'browser.key'
    $bytes = New-Object byte[] 32
    $random = [Security.Cryptography.RandomNumberGenerator]::Create()
    try { $random.GetBytes($bytes) } finally { $random.Dispose() }
    [IO.File]::WriteAllBytes($key, $bytes)
    if ($env:OS -ne 'Windows_NT') { chmod 600 $key }
    $listener = New-Object Net.Sockets.TcpListener ([Net.IPAddress]::Loopback, 0)
    $listener.Start(); $port = $listener.LocalEndpoint.Port; $listener.Stop()
    $origin = "http://127.0.0.1:$port"
    $postgresPort = if ($env:PGPORT) { $env:PGPORT } else { 5432 }
    # The connection string goes through the environment, as it holds a password.
    $env:ConnectionStrings__RuntimeDb = "Host=127.0.0.1;Port=$postgresPort;Database=$database;Username=eisc_app;Password=$RuntimePassword"
    $dll = Join-Path $repo 'src\EI.Api\bin\Debug\net9.0\EI.Api.dll'
    $api = Start-Process dotnet -PassThru -WorkingDirectory $work -RedirectStandardOutput (Join-Path $work 'api.log') `
        -RedirectStandardError (Join-Path $work 'api-error.log') -ArgumentList @("`"$dll`"", '--DemoMode=true', '--Agency:Id=AGY-A',
            '--Features:AiEnabled=false', '--Api:BindAddress=127.0.0.1', "--Api:Port=$port", '--BrowserAuth:Enabled=true',
            "--BrowserAuth:Origin=$origin", "--BrowserAuth:KeyPath=`"$key`"", '--BrowserAuth:DataMode=synthetic')
    try {
        $headers = @{ 'X-EISC-Request' = 'browser'; Origin = $origin }
        $queue = $null
        foreach ($attempt in 1..40) {
            if ($api.HasExited) { throw 'FAILED: the API stopped during startup.' }
            try { $queue = Invoke-RestMethod "$origin/api/workspace/queue" -Headers $headers; break } catch { Start-Sleep -Milliseconds 500 }
        }
        Assert-That (@($queue.cases | Where-Object { $_.caseId -eq 'DEMO-001' }).Count -eq 1) 'The queue did not show DEMO-001 after a reset.'
    }
    finally { if (-not $api.HasExited) { Stop-Process -Id $api.Id -Force; $api.WaitForExit() } }
    Write-Output 'M11_QUEUE_AFTER_RESET_PASS'

    # An ordinary database is unclassified until it is labelled, once.
    Invoke-EiscPostgres $connection 'createdb' @($ordinary) | Out-Null
    $plain = @{ AdminPassword = $AdminPassword; Database = $ordinary; PostgresBin = $connection.Bin }
    Assert-Refused { & $label @plain -DatabaseProfile live -Confirmation "LABEL $ordinary live" } 'not up to date'
    & (Join-Path $scripts 'Initialize-EiscPostgres.ps1') @plain -RuntimePassword $RuntimePassword `
        -MigrationPath (Join-Path $repo 'deploy\local-runtime\database-update.sql') | Out-Null
    Assert-That ((Get-EiscDatabaseProfile $connection $ordinary) -eq 'unclassified') 'An ordinary database was labelled by itself.'
    & $label @plain -DatabaseProfile live -Confirmation "LABEL $ordinary live" | Out-Null
    Assert-That ((Get-EiscDatabaseProfile $connection $ordinary) -eq 'live') 'The live label was not stored.'
    Assert-Refused { & $label @plain -DatabaseProfile test -Confirmation "LABEL $ordinary test" } 'already labelled'
    Assert-Refused { Assert-EiscNotLive $connection $ordinary } 'labelled as live'
    Write-Output 'M15_DATABASE_PROFILE_PASS'
}
finally {
    Remove-Item Env:ConnectionStrings__RuntimeDb -ErrorAction SilentlyContinue
    foreach ($name in @($database, $ordinary)) { Invoke-EiscPostgres $connection 'dropdb' @('--if-exists', '--force', $name) | Out-Null }
    Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue
}
