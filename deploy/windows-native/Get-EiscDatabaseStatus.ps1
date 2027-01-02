<#
.SYNOPSIS
Reports migrations, seed, audit chain and blob consistency of one database.

.DESCRIPTION
Changes nothing. Prints JSON and exits with code 1 if migrations are missing,
the audit chain is broken, or a recorded blob is missing or damaged. Orphaned
files, files of a disposal that are back and disposals the database does not
hold (after a restore of an older backup) are reported but are not a failure.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)] [string]$AdminPassword,
    [string]$Database = 'eisc',
    [string]$AdminUser = 'postgres',
    [string]$BlobRoot,
    [string]$PostgresBin
)

$ErrorActionPreference = 'Stop'
Import-Module (Join-Path $PSScriptRoot 'EiscDatabase.psm1') -Force
Assert-EiscDatabaseName $Database
if (-not $BlobRoot) { $BlobRoot = Get-EiscBlobRoot $Database }
$connection = New-EiscConnection $PostgresBin $AdminUser $AdminPassword
if (-not (Test-EiscDatabase $connection $Database)) { throw "Database $Database does not exist." }

$applied = @(Get-EiscAppliedMigrations $connection $Database)
$pending = @(Get-EiscMigrations | Where-Object { $applied -notcontains $_ })
$result = [ordered]@{ database = $Database; profile = Get-EiscDatabaseProfile $connection $Database; lastMigration = $applied | Select-Object -Last 1; pendingMigrations = $pending }
$healthy = $applied.Count -gt 0 -and $pending.Count -eq 0

if ($applied.Count -gt 0) {
    $agency = Invoke-EiscSql $connection $Database 'SELECT id FROM agency;'
    $result.agency = $agency
    $result.demoSeed = (Invoke-EiscSql $connection $Database "SELECT EXISTS(SELECT 1 FROM synthetic_fixture WHERE id='DEMO-001');") -eq 't'
    $result.cases = [int](Invoke-EiscSql $connection $Database 'SELECT count(*) FROM "case";')
    $scope = "$agency".Replace("'", "''")
    $result.auditChainValid = (Invoke-EiscSql $connection $Database "SET eisc.agency_id='$scope'; SELECT eisc_verify_audit_chain();") -eq 't'
    $result.blobs = Get-EiscBlobReport $connection $Database $BlobRoot
    # Reported, not a failure: the disposal is carried out again from the Disposals page.
    $result.outstandingDisposals = @(Get-EiscOutstandingDisposals $connection $Database $BlobRoot)
    $healthy = $healthy -and $result.auditChainValid -and
        $result.blobs.missing.Count -eq 0 -and $result.blobs.damaged.Count -eq 0
}

$result.consistent = $healthy
$result | ConvertTo-Json -Depth 4
if (-not $healthy) { exit 1 }
