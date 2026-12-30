<#
.SYNOPSIS
Runs the synthetic drafting trial against models already installed in Ollama.

.DESCRIPTION
Builds src/EI.DraftTrial and drafts all 32 invented cases with each model. The
program contains its cases, so it cannot be given a real record. It contacts
only 127.0.0.1, never downloads a model and refuses Ollama cloud models. It
opens no EISC database. With -Suite fresh, fresh-2, fresh-3 or fresh-4 it drafts the 20 fresh cases
instead, and marks them by fixed rules. Press Ctrl+C to stop; finished drafts are kept.

Results go to a new folder per model: run.json, score.json, summary.txt and
review.html, the page on which a person reviews the drafts.

.EXAMPLE
powershell -NoProfile -ExecutionPolicy Bypass -File tests\drafting\Invoke-DraftingTrial.ps1 -Model qwen3:4b, gemma4:latest
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string[]]$Model,
    [string]$OutputDirectory,
    [int]$Port = 11434,
    [ValidateSet('guide', 'fresh', 'fresh-2', 'fresh-3', 'fresh-4')][string]$Suite = 'guide'
)

$ErrorActionPreference = 'Stop'
$Root = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path

# "powershell -File" passes a comma-separated list as one string.
$Model = @($Model | ForEach-Object { $_ -split ',' } | ForEach-Object { $_.Trim() } | Where-Object { $_ })

if (-not $OutputDirectory) {
    $Base = if ($env:LOCALAPPDATA) { $env:LOCALAPPDATA } else { [IO.Path]::GetTempPath() }
    $OutputDirectory = Join-Path (Join-Path $Base 'EISC-DraftTrial') (Get-Date -Format 'yyyyMMdd-HHmmss')
}

$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_NOLOGO = '1'
$Project = Join-Path $Root 'src/EI.DraftTrial/EI.DraftTrial.csproj'
dotnet build $Project -c Release -v quiet
if ($LASTEXITCODE -ne 0) { throw 'The drafting trial did not build.' }

$Failed = @()
$Folders = @()
foreach ($Name in $Model) {
    $Folder = Join-Path $OutputDirectory ($Name -replace '[^A-Za-z0-9._-]', '-')
    Write-Host "`n=== $Name ===" -ForegroundColor Cyan
    dotnet run --project $Project -c Release --no-build -- run --model $Name --output $Folder --suite $Suite --port $Port --allow-model-calls
    if ($LASTEXITCODE -ne 0) { $Failed += $Name } else { $Folders += $Folder }
}

Write-Host "`n=== Results ===" -ForegroundColor Cyan
foreach ($Folder in $Folders) {
    Get-Content -LiteralPath (Join-Path $Folder 'summary.txt') | Write-Host
    Write-Host "Review page: $(Join-Path $Folder 'review.html')`n"
}
if ($Failed.Count) {
    Write-Host "DRAFT_TRIAL_INCOMPLETE: $($Failed -join ', ')" -ForegroundColor Red
    exit 1
}
Write-Host 'DRAFT_TRIAL_COMPLETE' -ForegroundColor Green
