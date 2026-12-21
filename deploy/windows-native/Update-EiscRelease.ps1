[CmdletBinding()]param([Parameter(Mandatory=$true)][string]$BundlePath,[Parameter(Mandatory=$true)][string]$InstallDirectory)
& (Join-Path $PSScriptRoot 'Install-EiscRelease.ps1') -BundlePath $BundlePath -InstallDirectory $InstallDirectory
Write-Output 'EISC_UPDATE_PASS'
