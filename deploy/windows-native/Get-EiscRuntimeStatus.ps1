<#
.SYNOPSIS
Reports the API and worker processes, the blob folder, whether the disks that hold EISC data are encrypted, and
whether a backup key is set.

.DESCRIPTION
The disk check reads BitLocker protection for each drive and needs no administrator rights. not_available means the
drive cannot use BitLocker, as on Windows Home; full disk encryption needs Windows Pro or Server.
#>
[CmdletBinding()]
param(
    [string]$RuntimeDirectory,
    [string]$BlobRoot,
    [string]$BackupRoot,
    [string]$DataDirectory,
    [string]$KeyPath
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

# The drives of the blobs, the backups and, when given, the PostgreSQL data folder.
Import-Module (Join-Path $PSScriptRoot 'EiscDatabase.psm1') -Force
if (-not $BackupRoot) { $BackupRoot = Join-Path $PSScriptRoot 'backups' }
$places = [ordered]@{ blobs = $BlobRoot; backups = $BackupRoot }
if ($DataDirectory) { $places.database = $DataDirectory }
$result.disks = @($places.Keys | ForEach-Object { $disk = Get-EiscDiskEncryption $places[$_]; $disk.holds = $_; $disk })
$result.disks_encrypted = -not ($result.disks | Where-Object { -not $_.encrypted })
$result.backup_key = [ordered]@{ configured = $false; keyId = $null; problem = $null }
try {
    $key = Resolve-EiscBackupKey $KeyPath $BackupRoot
    if ($key) { $result.backup_key.configured = $true; $result.backup_key.keyId = $key.Id }
}
catch { $result.backup_key.problem = $_.Exception.Message }
$result | ConvertTo-Json
