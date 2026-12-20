[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [int]$ProcessId,
    [string]$EvidencePath = (Join-Path $env:TEMP 'eisc-windows-air-gap.json'),
    [int]$DurationSeconds = 10,
    [string[]]$AllowedRemoteAddresses = @('127.0.0.1', '::1')
)

$ErrorActionPreference = 'Stop'

if (-not (Get-Process -Id $ProcessId -ErrorAction SilentlyContinue)) {
    throw "Target process does not exist: $ProcessId"
}

$observations = [System.Collections.Generic.List[object]]::new()
$deadline = (Get-Date).AddSeconds($DurationSeconds)

while ((Get-Date) -lt $deadline) {
    $connections = @(Get-NetTCPConnection -OwningProcess $ProcessId -ErrorAction SilentlyContinue)
    foreach ($connection in $connections) {
        $observations.Add([pscustomobject]@{
            timestamp = (Get-Date).ToUniversalTime().ToString('o')
            state = [string]$connection.State
            localAddress = [string]$connection.LocalAddress
            localPort = [int]$connection.LocalPort
            remoteAddress = [string]$connection.RemoteAddress
            remotePort = [int]$connection.RemotePort
            owningProcessId = [int]$ProcessId
        })
    }
    Start-Sleep -Milliseconds 100
}

$violations = @($observations | Where-Object {
    $_.remoteAddress -and
    $_.remoteAddress -notin @('0.0.0.0', '::', '127.0.0.1', '::1') -and
    $_.remoteAddress -notin $AllowedRemoteAddresses
})

$result = [pscustomobject]@{
    schema = 'eisc.windows-air-gap.v1'
    processId = $ProcessId
    startedAt = $observations[0].timestamp
    durationSeconds = $DurationSeconds
    observations = @($observations)
    violations = @($violations)
    passed = ($violations.Count -eq 0)
}

$parent = Split-Path -Parent $EvidencePath
if ($parent) { New-Item -ItemType Directory -Force -Path $parent | Out-Null }
$result | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $EvidencePath -Encoding UTF8

if (-not $result.passed) {
    Write-Error ("WINDOWS_AIR_GAP_FAIL: {0}" -f $violations.Count)
    exit 1
}

Write-Output 'WINDOWS_AIR_GAP_PASS'
Write-Output ("Evidence: {0}" -f $EvidencePath)
