param(
    [string]$EvidenceDirectory
)

$ErrorActionPreference = 'Stop'

$Root = (
    Resolve-Path (Join-Path $PSScriptRoot '../..')
).Path

if ([string]::IsNullOrWhiteSpace($EvidenceDirectory)) {
    $Parent = if ($env:LOCALAPPDATA) {
        Join-Path $env:LOCALAPPDATA 'EISC-M1Mutation'
    } else {
        Join-Path ([IO.Path]::GetTempPath()) 'EISC-M1Mutation'
    }

    $EvidenceDirectory = Join-Path $Parent (
        (Get-Date -Format 'yyyyMMdd-HHmmss') +
        '-' + [guid]::NewGuid().ToString('N')
    )
}

$EvidenceDirectory = [IO.Path]::GetFullPath($EvidenceDirectory)

if (Test-Path -LiteralPath $EvidenceDirectory) {
    throw "Evidence directory already exists: $EvidenceDirectory"
}

[void][IO.Directory]::CreateDirectory($EvidenceDirectory)

$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE = 'true'
$env:DOTNET_NOLOGO = '1'

Write-Host "Mutation evidence: $EvidenceDirectory"

Push-Location $Root

try {
    $Commit = (& git rev-parse HEAD).Trim()

    if ($LASTEXITCODE -ne 0) {
        throw 'Cannot determine candidate commit.'
    }

    $Dirty = @(& git status --porcelain)

    if ($LASTEXITCODE -ne 0 -or $Dirty.Count -ne 0) {
        throw 'Mutation candidate must be a clean commit.'
    }

    & dotnet tool restore

    if ($LASTEXITCODE -ne 0) {
        throw 'Pinned mutation tool restore failed.'
    }

    Push-Location (Join-Path $Root 'src/EI.Rules')

    try {
        & dotnet tool run dotnet-stryker -- `
            --config-file stryker-config.json `
            --output $EvidenceDirectory

        $StrykerExit = $LASTEXITCODE
    }
    finally {
        Pop-Location
    }

    if ($StrykerExit -ne 0) {
        throw "Stryker failed with exit $StrykerExit."
    }

    $Reports = @(Get-ChildItem `
        -LiteralPath $EvidenceDirectory `
        -Filter 'mutation-report.json' `
        -File -Recurse)

    if ($Reports.Count -ne 1) {
        throw "Expected exactly one fresh mutation JSON report."
    }

    $Report = Get-Content `
        -LiteralPath $Reports[0].FullName `
        -Raw | ConvertFrom-Json

    if ($null -eq $Report.files) {
        throw 'Mutation report contains no source files.'
    }

    $RequiredFiles = @(
        'ReferralDeadlines.cs'
        'CalendarRules.cs'
        'EvidenceRules.cs'
        'ConsentRules.cs'
        'TransitionRules.cs'
        'AuthorizationRules.cs'
        'BillingCalculationRules.cs'
        'RevenueCycleRules.cs'
    )

    $Rows = @(
        foreach ($File in $Report.files.PSObject.Properties) {
            $Name = ($File.Name -split '[/\\]')[-1]

            foreach ($Mutant in $File.Value.mutants) {
                [pscustomobject]@{
                    File = $Name
                    Id = $Mutant.id
                    Status = [string]$Mutant.status
                    Reason = [string]$Mutant.statusReason
                    Line = $Mutant.location.start.line
                    Mutation = $Mutant.mutatorName
                    Replacement = $Mutant.replacement
                }
            }
        }
    )

    foreach ($Name in $RequiredFiles) {
        if (@($Rows | Where-Object {
            $_.File -ceq $Name -and
            $_.Status -cnotin @('CompileError', 'Ignored')
        }).Count -eq 0) {
            throw "Rule module has no valid mutants: $Name"
        }
    }

    if ($Rows.Count -eq 0) {
        throw 'No mutants produced.'
    }

    $AllowedStatuses = @(
        'Killed'
        'Survived'
        'NoCoverage'
        'Timeout'
        'CompileError'
        'Ignored'
    )

    # Recognize only the specific automatic Stryker filter.
    # All other ignored or unresolved statuses fail closed.
    $Unexpected = @($Rows | Where-Object {
        $_.Status -cnotin $AllowedStatuses -or
        (
            $_.Status -ceq 'Ignored' -and
            (
                $_.Reason -cne 'Removed by block already covered filter' -or
                $_.Mutation -cne 'Block removal mutation'
            )
        )
    })

    if ($Unexpected.Count -ne 0) {
        $Unexpected | Format-Table -AutoSize | Out-Host
        throw 'Mutation report contains unresolved or ignored mutants.'
    }

    # Conservative denominator: include known automatically
    # filtered mutants as non-killed, along with survivors,
    # uncovered mutants and timeouts.
    # Only non-compiling mutants are excluded.
    $Valid = @($Rows | Where-Object {
        $_.Status -cne 'CompileError'
    })

    $Killed = @($Valid | Where-Object {
        $_.Status -eq 'Killed'
    }).Count

    $Total = $Valid.Count

    if ($Total -eq 0) {
        throw 'No valid mutation denominator.'
    }

    $Score = 100.0 * $Killed / $Total

    # Avoid rounding a score below 80% up to a pass.
    $Passed = (100L * $Killed) -ge (80L * $Total)

    $Modules = @(
        $Valid |
            Group-Object File |
            ForEach-Object {
                $GroupKilled = @($_.Group | Where-Object {
                    $_.Status -eq 'Killed'
                }).Count

                [pscustomobject]@{
                    Module = $_.Name
                    Killed = $GroupKilled
                    Total = $_.Count
                    KillRate = [math]::Round(
                        100.0 * $GroupKilled / $_.Count, 2)
                }
            }
    )

    $Summary = [ordered]@{
        CandidateCommit = $Commit
        ToolVersion = '4.16.0'
        RuleProject = 'EI.Rules.csproj'
        Killed = $Killed
        ValidMutants = $Total
        Survived = @($Valid | Where-Object {
            $_.Status -eq 'Survived'
        }).Count
        NoCoverage = @($Valid | Where-Object {
            $_.Status -eq 'NoCoverage'
        }).Count
        Timeout = @($Valid | Where-Object {
            $_.Status -eq 'Timeout'
        }).Count
        AutomaticallyFiltered = @($Valid | Where-Object {
            $_.Status -ceq 'Ignored'
        }).Count
        CompileErrors = @($Rows | Where-Object {
            $_.Status -eq 'CompileError'
        }).Count
        KillRate = $Score
        RequiredKillRate = 80
        Passed = $Passed
        Modules = $Modules
    }

    $Summary |
        ConvertTo-Json -Depth 8 |
        Set-Content (
            Join-Path $EvidenceDirectory 'qualification.json'
        ) -Encoding UTF8

    $Valid |
        Where-Object { $_.Status -ne 'Killed' } |
        Export-Csv `
            -LiteralPath (
                Join-Path $EvidenceDirectory 'survivors.csv'
            ) `
            -NoTypeInformation `
            -Encoding UTF8

    $Modules | Format-Table -AutoSize | Out-Host

    Write-Host "Killed: $Killed / $Total"
    Write-Host ('Strict kill rate: {0:F4}%' -f $Score)
    Write-Host "Evidence: $EvidenceDirectory"

    $CurrentHead = (& git rev-parse HEAD).Trim()

    if ($LASTEXITCODE -ne 0 -or $CurrentHead -cne $Commit) {
        throw 'Candidate commit changed during mutation testing.'
    }

    $Dirty = @(& git status --porcelain)

    if ($LASTEXITCODE -ne 0 -or $Dirty.Count -ne 0) {
        throw 'Mutation testing left unexpected working tree changes.'
    }

    if (-not $Passed) {
        Write-Host 'M1_MUTATION_GATE_FAIL' -ForegroundColor Red
        throw "Actual mutation kill rate is below 80%."
    }

    Write-Host "M1_MUTATION_GATE_PASS: $Commit" `
        -ForegroundColor Green
}
finally {
    Pop-Location
}
