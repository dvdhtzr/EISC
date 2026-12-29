[CmdletBinding()]
param([Parameter(Mandatory=$true)][string]$BundlePath,[string]$InstallDirectory)
# Set here, not in param(): Windows PowerShell leaves $PSScriptRoot empty there
# when a script is started with -File.
if (-not $InstallDirectory) { $InstallDirectory = Join-Path $PSScriptRoot 'installed' }
$ErrorActionPreference='Stop'; if (!(Test-Path $BundlePath)) { throw "Bundle not found: $BundlePath" }
$temp=Join-Path ([IO.Path]::GetTempPath()) ('eisc-install-'+[guid]::NewGuid()); New-Item $temp -ItemType Directory|Out-Null
try { Expand-Archive $BundlePath $temp -Force; if (!(Test-Path (Join-Path $temp 'manifest.json'))) { throw 'Release manifest missing.' }; $sum=Get-Content (Join-Path $temp 'SHA256SUMS'); foreach($line in $sum){$parts=$line -split ' \*',2; if((Get-FileHash (Join-Path $temp $parts[1]) -Algorithm SHA256).Hash -ne $parts[0].ToUpper()){throw "Checksum mismatch: $($parts[1])"}}; New-Item $InstallDirectory -ItemType Directory -Force|Out-Null; Copy-Item (Join-Path $temp '*') $InstallDirectory -Recurse -Force; Write-Output 'EISC_INSTALL_PASS' } finally { Remove-Item $temp -Recurse -Force -ErrorAction SilentlyContinue }
