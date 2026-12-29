[CmdletBinding()]
param([string]$RuntimeDirectory)

$ErrorActionPreference = 'Stop'
# Set here, not in param(): Windows PowerShell leaves $PSScriptRoot empty there
# when a script is started with -File.
if (-not $RuntimeDirectory) { $RuntimeDirectory = Join-Path $PSScriptRoot 'runtime' }
foreach ($name in @('api', 'worker')) {
    $pidPath = Join-Path $RuntimeDirectory "$name.pid"
    $pidValue = Get-Content -LiteralPath $pidPath -ErrorAction SilentlyContinue
    if ($pidValue) {
        $process = Get-Process -Id ([int]$pidValue) -ErrorAction SilentlyContinue
        if ($process) {
            Stop-Process -Id $process.Id -Force
            Write-Output "WINDOWS_NATIVE_$($name.ToUpperInvariant())_STOPPED PID=$($process.Id)"
        }
        Remove-Item -LiteralPath $pidPath -Force -ErrorAction SilentlyContinue
    }
}
