[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)] [string]$RuntimePassword,
    [string]$AgencyId = 'EISC-LOCAL',
    [ValidatePattern('^[a-z_][a-z0-9_]*$')] [string]$Database = 'eisc',
    [string]$WorkerActorId = 'LOCAL-WORKER-001',
    [string]$WorkerProject,
    [string]$RuntimeDirectory,
    [switch]$NoBuild
)

$ErrorActionPreference = 'Stop'
# Set here, not in param(): Windows PowerShell leaves $PSScriptRoot empty there
# when a script is started with -File.
if (-not $WorkerProject) { $WorkerProject = Join-Path $PSScriptRoot '..\..\src\EI.Worker\EI.Worker.csproj' }
if (-not $RuntimeDirectory) { $RuntimeDirectory = Join-Path $PSScriptRoot 'runtime' }
New-Item -ItemType Directory -Force -Path $RuntimeDirectory | Out-Null
$connection = "Host=127.0.0.1;Port=5432;Database=$Database;Username=eisc_app;Password=$RuntimePassword;Pooling=true"
$logPath = Join-Path $RuntimeDirectory 'worker.log'
$errorLogPath = Join-Path $RuntimeDirectory 'worker-error.log'
$pidPath = Join-Path $RuntimeDirectory 'worker.pid'

$existing = Get-Content -LiteralPath $pidPath -ErrorAction SilentlyContinue
if ($existing -and (Get-Process -Id ([int]$existing) -ErrorAction SilentlyContinue)) {
    throw "EISC worker is already running with PID $existing."
}

$arguments = @('run', '--project', $WorkerProject, '--no-launch-profile')
if ($NoBuild) { $arguments += '--no-build' }
$arguments += @('--'
    "--ConnectionStrings:RuntimeDb=$connection"
    "--Agency:Id=$AgencyId"
    "--Worker:ActorId=$WorkerActorId"
    '--Features:AiEnabled=false'
)
$process = Start-Process dotnet -ArgumentList $arguments -WorkingDirectory (Join-Path $PSScriptRoot '..\..') -RedirectStandardOutput $logPath -RedirectStandardError $errorLogPath -PassThru
$process.Id | Set-Content -LiteralPath $pidPath -Encoding ascii
Write-Output "WINDOWS_NATIVE_WORKER_STARTED PID=$($process.Id)"
