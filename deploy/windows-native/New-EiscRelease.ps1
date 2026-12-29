[CmdletBinding()]
param(
    [string]$OutputDirectory,
    [string]$Version = 'M8'
)
$ErrorActionPreference = 'Stop'
# Set here, not in param(): Windows PowerShell leaves $PSScriptRoot empty there
# when a script is started with -File.
if (-not $OutputDirectory) { $OutputDirectory = Join-Path $PSScriptRoot 'releases' }
$repo = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
$stage = Join-Path ([IO.Path]::GetTempPath()) "eisc-release-$stamp"
$bundle = Join-Path $OutputDirectory "eisc-$Version-$stamp.zip"
try {
    New-Item -ItemType Directory -Force -Path $stage,$OutputDirectory | Out-Null
    foreach ($path in @('src','deploy\windows-native','deploy\sql','tests\acceptance','tests\seed','global.json','Directory.Build.props','README.md')) {
        $source = Join-Path $repo $path
        $dest = Join-Path $stage $path
        if (Test-Path $source -PathType Container) { Copy-Item $source $dest -Recurse -Force } else { New-Item (Split-Path $dest) -ItemType Directory -Force | Out-Null; Copy-Item $source $dest -Force }
    }
    Get-ChildItem $stage -Recurse -File | Where-Object { $_.FullName -notmatch '\\(bin|obj|runtime|backups|releases)\\' } |
        Get-FileHash -Algorithm SHA256 | ForEach-Object { "{0} *{1}" -f $_.Hash.ToLowerInvariant(), $_.Path.Substring($stage.Length + 1) } |
        Sort-Object | Set-Content (Join-Path $stage 'SHA256SUMS') -Encoding ascii
    [ordered]@{ schema='eisc.release.v1'; version=$Version; created_utc=[DateTime]::UtcNow.ToString('o'); ai_enabled=$false; air_gap=$true; files=(Get-Content (Join-Path $stage 'SHA256SUMS')) } |
        ConvertTo-Json -Depth 4 | Set-Content (Join-Path $stage 'manifest.json') -Encoding utf8
    Compress-Archive -Path (Join-Path $stage '*') -DestinationPath $bundle -CompressionLevel Optimal
    Get-FileHash $bundle -Algorithm SHA256 | ForEach-Object { "{0} *{1}" -f $_.Hash.ToLowerInvariant(), (Split-Path $bundle -Leaf) } | Set-Content "$bundle.sha256" -Encoding ascii
    Write-Output "EISC_RELEASE_PASS PATH=$bundle"
} finally { if (Test-Path $stage) { Remove-Item $stage -Recurse -Force } }
