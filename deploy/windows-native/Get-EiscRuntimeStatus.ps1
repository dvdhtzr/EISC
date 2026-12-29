[CmdletBinding()]
param(
    [string]$RuntimeDirectory,
    [string]$BlobRoot
)

# Set here, not in param(): Windows PowerShell leaves $PSScriptRoot empty there
# when a script is started with -File.
if (-not $RuntimeDirectory) { $RuntimeDirectory = Join-Path $PSScriptRoot 'runtime' }
if (-not $BlobRoot) { $BlobRoot = Join-Path $PSScriptRoot '..\..\data\blobs' }

$result = [ordered]@{}
foreach ($name in @('api', 'worker')) {
    $pidPath = Join-Path $RuntimeDirectory "$name.pid"
    $pidValue = Get-Content -LiteralPath $pidPath -ErrorAction SilentlyContinue
    $result[$name] = [ordered]@{ pid = $pidValue; running = [bool]($pidValue -and (Get-Process -Id ([int]$pidValue) -ErrorAction SilentlyContinue)) }
}
$result.blob_root = Test-Path -LiteralPath $BlobRoot
$result | ConvertTo-Json
