[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][string]$RuntimePassword,
    [int]$ApiPort = 5080,
    # The demo identity (OSC-001) and the DEMO-001 seed both belong to AGY-A.
    [ValidateSet('AGY-A')][string]$AgencyId = 'AGY-A',
    # Prepared by Initialize-EiscDemoDatabase.ps1; never the ordinary 'eisc' runtime database.
    [ValidatePattern('^eisc_demo(_[a-z0-9_]+)?$')][string]$Database = 'eisc_demo',
    [string]$RuntimeDirectory,
    [switch]$StartWebDevServer
)

$ErrorActionPreference = 'Stop'
# Set here, not in param(): Windows PowerShell leaves $PSScriptRoot empty there
# when a script is started with -File.
if (-not $RuntimeDirectory) { $RuntimeDirectory = Join-Path $PSScriptRoot 'runtime' }
$repo = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$apiDll = Join-Path $repo 'src\EI.Api\bin\Debug\net9.0\EI.Api.dll'
$webRoot = Join-Path $repo 'web\dist'
if (-not (Test-Path (Join-Path $webRoot 'index.html'))) {
    throw "Browser assets are missing. Run: cd web; npm ci; npm run build"
}
New-Item -ItemType Directory -Force -Path $RuntimeDirectory | Out-Null
dotnet build (Join-Path $repo 'src\EI.sln') -c Debug --nologo -v minimal
if ($LASTEXITCODE -ne 0) { throw 'The EISC solution build failed; demo was not started.' }

$demoKey = Join-Path $RuntimeDirectory 'demo-browser.key'
$demoKeyBytes = New-Object byte[] 32
$demoRng = [Security.Cryptography.RandomNumberGenerator]::Create()
try { $demoRng.GetBytes($demoKeyBytes) } finally { $demoRng.Dispose() }
[IO.File]::WriteAllBytes($demoKey, $demoKeyBytes)

& (Join-Path $PSScriptRoot 'Start-EiscWorker.ps1') -RuntimePassword $RuntimePassword -AgencyId $AgencyId -Database $Database -NoBuild
$connection = "Host=127.0.0.1;Port=5432;Database=$Database;Username=eisc_app;Password=$RuntimePassword;Pooling=true"
$arguments = @($apiDll,
    "--ConnectionStrings:RuntimeDb=$connection", "--Agency:Id=$AgencyId",
    '--DemoMode=true', '--Api:BindAddress=127.0.0.1', "--Api:Port=$ApiPort",
    '--Features:AiEnabled=false', "--Blobs:RootPath=$repo\data\blobs-$Database",
    '--BrowserAuth:Enabled=true', "--BrowserAuth:Origin=http://127.0.0.1:$ApiPort",
    "--BrowserAuth:KeyPath=$demoKey", '--BrowserAuth:DataMode=synthetic',
    "--BrowserAuth:WebRoot=$webRoot")
$apiLog = Join-Path $RuntimeDirectory 'demo-api.log'
$apiError = Join-Path $RuntimeDirectory 'demo-api-error.log'
$api = Start-Process dotnet -ArgumentList $arguments -WorkingDirectory $repo -RedirectStandardOutput $apiLog -RedirectStandardError $apiError -PassThru
$api.Id | Set-Content (Join-Path $RuntimeDirectory 'api.pid') -Encoding ascii
$ready = $false
foreach ($attempt in 1..60) {
    if ($api.HasExited) { break }
    try { $ready = [bool](Invoke-RestMethod "http://127.0.0.1:$ApiPort/status").demo_mode } catch { $ready = $false }
    if ($ready) { break }
    Start-Sleep -Milliseconds 500
}
if (-not $ready) {
    & (Join-Path $PSScriptRoot 'Stop-EiscRuntime.ps1') -RuntimeDirectory $RuntimeDirectory | Out-Null
    Get-Content -LiteralPath $apiError -ErrorAction SilentlyContinue | Select-Object -First 1 | Write-Warning
    throw "EISC did not start in Demo Mode. If the message above is about the database, run Initialize-EiscDemoDatabase.ps1. See also $apiError"
}
if ($StartWebDevServer) { Start-Process npm -ArgumentList @('run','dev','--','--host','127.0.0.1') -WorkingDirectory (Join-Path $repo 'web') | Out-Null }
Write-Output "EISC_DEMO_STARTED API=http://127.0.0.1:$ApiPort/queue"
Write-Output 'No certificates or browser prompts are required in Demo Mode.'
