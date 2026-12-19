param(
    [string]$EvidenceDirectory = (
        [IO.Path]::Combine([IO.Path]::GetTempPath(), ('EISC-M2-' + [guid]::NewGuid().ToString('N')))
    ),
    [switch]$TraceLinux
)

$ErrorActionPreference = 'Stop'

Set-Location (Join-Path $PSScriptRoot '../..')

$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE = 'true'
$env:DOTNET_NOLOGO = '1'

function Run([string]$Exe,[string[]]$Arguments) {
    $IsSqlScript = (
        $Exe -eq 'docker' -and
        $Arguments[0] -eq 'exec' -and
        $Arguments -contains 'psql' -and
        $Arguments -contains '-f'
    )

    if ($IsSqlScript) {
        $Index = [Array]::IndexOf(
            $Arguments, '-f'
        ) + 1

        $SqlFile = $Arguments[$Index]

        $Name = [IO.Path]::GetFileNameWithoutExtension(
            $SqlFile
        )

        $Log = Join-Path $EvidenceDirectory (
            'sql-diagnostic-' + $Name + '.txt'
        )

        $PreviousPreference = $ErrorActionPreference

        try {
            $ErrorActionPreference = 'Continue'
            $PSNativeCommandUseErrorActionPreference = $false

            & $Exe @Arguments 2>&1 |
                ForEach-Object {
                    $Line = $_.ToString()

                    Add-Content -LiteralPath $Log `
                        -Value $Line -Encoding UTF8

                    Write-Output $Line
                }

            $ExitCode = $LASTEXITCODE
        }
        finally {
            $ErrorActionPreference = $PreviousPreference
        }

        if ($ExitCode -ne 0) {
            Write-Host "`n=== POSTGRESQL SCRIPT FAILURE ===" `
                -ForegroundColor Red

            Write-Host "SQL script: $SqlFile"

            Get-Content -LiteralPath $Log -Tail 80 |
                Out-Host

            throw "PostgreSQL script $SqlFile failed with exit $ExitCode."
        }

        return
    }

    $IsLiveRunner = (
        $Arguments.Count -gt 0 -and
        $Arguments[-1] -like '*EI.Tests.Persistence.dll'
    )

    if ($IsLiveRunner) {
        $Log = Join-Path `
            $EvidenceDirectory 'live-runner-diagnostic.txt'

        $PreviousPreference = $ErrorActionPreference

        try {
            $ErrorActionPreference = 'Continue'
            $PSNativeCommandUseErrorActionPreference = $false

            & $Exe @Arguments 2>&1 |
                ForEach-Object {
                    $Line = $_.ToString()

                    Add-Content -LiteralPath $Log `
                        -Value $Line -Encoding UTF8

                    Write-Host $Line
                    Write-Output $Line
                }

            $ExitCode = $LASTEXITCODE
        }
        finally {
            $ErrorActionPreference = $PreviousPreference
        }
    } else {
        & $Exe @Arguments
        $ExitCode = $LASTEXITCODE
    }

    if ($ExitCode -ne 0) {
        throw "$Exe failed with exit $ExitCode."
    }
}

[void][IO.Directory]::CreateDirectory($EvidenceDirectory)

$EvidenceDirectory = (
    Resolve-Path $EvidenceDirectory
).Path

$PgImage = 'pgvector/pgvector:pg16'
$BlobImage = 'eisc/minio:RELEASE.2025-10-15T17-29-55Z'
$RunnerImage = 'mcr.microsoft.com/dotnet/aspnet:9.0'

# Build MinIO from its pinned upstream source before starting
# isolated runtime containers. Never pull an unofficial image.

$LocalImages = @(
    Run 'docker' @(
        'image','ls','--format',
        '{{.Repository}}:{{.Tag}}'
    )
)

if ($BlobImage -cnotin $LocalImages) {
    Run 'docker' @(
        'build',
        '--tag',$BlobImage,
        '--file','deploy/minio/Dockerfile',
        'deploy/minio'
    ) | Out-Host
}

$ImageJson = @(
    Run 'docker' @('image','inspect',$BlobImage)
)

$ImageInfo = ($ImageJson -join "`n") | ConvertFrom-Json

$MinioVersion = $ImageInfo.Config.Labels.'org.opencontainers.image.version'

if ($MinioVersion -cne 'RELEASE.2025-10-15T17-29-55Z') {
    throw 'Unexpected locally built MinIO version.'
}

$Images = @($PgImage)

if (-not $TraceLinux) {
    $Images += $RunnerImage
}

# Development-time dependency acquisition occurs before
# any isolated test container is started.

foreach ($Image in $Images) {
    $Existing = @(
        Run 'docker' @(
            'image','ls','--format',
            '{{.Repository}}:{{.Tag}}'
        )
    )

    if ($Image -cnotin $Existing) {
        Run 'docker' @('pull',$Image) | Out-Host
    }
}

Run 'dotnet' @('tool','restore') | Out-Host

Run 'dotnet' @(
    'build','src/EI.sln','-c','Release'
) | Out-Host

$Sql = Join-Path $EvidenceDirectory 'migration.sql'
$Publish = Join-Path $EvidenceDirectory 'runner'

Run 'dotnet' @(
    'tool','run','dotnet-ef','--',
    'migrations','script',
    '--project','src/EI.Data',
    '--startup-project','src/EI.Data',
    '--context','EiscDbContext',
    '--output',$Sql
) | Out-Host

Run 'dotnet' @(
    'publish',
    'src/EI.Tests.Persistence/EI.Tests.Persistence.csproj',
    '-c','Release',
    '--no-restore',
    '--output',$Publish
) | Out-Host

function Invoke-IsolatedAcceptance {
    param(
        [bool]$WorkspaceOnly,
        [string]$PhaseEvidenceDirectory
    )

    $EvidenceDirectory = $PhaseEvidenceDirectory

    [void][IO.Directory]::CreateDirectory(
        $EvidenceDirectory
    )

    $ModeValue = if ($WorkspaceOnly) { '1' } else { '0' }

    $PhaseName = if ($WorkspaceOnly) {
        'M5 WORKSPACE HTTP'
    }
    else {
        'ORDINARY REGRESSION'
    }

    Write-Host "`n=== ISOLATED PHASE: $PhaseName ===" `
        -ForegroundColor Cyan

$Suffix = [guid]::NewGuid().ToString('N').Substring(0,12)

$Db = "eisc-m2-db-$Suffix"
$Blobs = "eisc-m2-blobs-$Suffix"

$Password = [guid]::NewGuid().ToString('N')
$BlobKey = 'eisc-probe-' + $Suffix
$BlobSecret = [guid]::NewGuid().ToString('N')

$CreatedDb = $false
$CreatedBlobs = $false

function PsqlFile(
    [string]$File,
    [string]$Name,
    [string]$Marker = ''
) {
    Run 'docker' @(
        'cp',
        (Resolve-Path $File).Path,
        "${Db}:/tmp/$Name.sql"
    ) | Out-Host

    $Output = @(
        Run 'docker' @(
            'exec',$Db,
            'psql','-U','postgres','-d','eisc_m2',
            '-v','ON_ERROR_STOP=1',
            '-f',"/tmp/$Name.sql"
        )
    )

    $Output |
        Tee-Object -FilePath (
            Join-Path $EvidenceDirectory "$Name.txt"
        ) | Out-Host

    if (
        $Marker -ne '' -and
        -not ($Output -join "`n").Contains($Marker)
    ) {
        throw "Expected acceptance marker missing: $Marker"
    }
}

try {
    Write-Host "`n=== START ISOLATED POSTGRESQL ==="

    Run 'docker' @(
        'run','-d','--rm',
        '--pull','never',
        '--network','none',
        '--name',$Db,
        '-e',"POSTGRES_PASSWORD=$Password",
        '-e','POSTGRES_DB=eisc_m2',
        $PgImage
    ) | Out-Host

    $CreatedDb = $true

    $Mode = (
        Run 'docker' @(
            'inspect','--format',
            '{{.HostConfig.NetworkMode}}',$Db
        ) | Select-Object -Last 1
    ).Trim()

    if ($Mode -cne 'none') {
        throw 'Database network isolation failed.'
    }

    $Ready = $false

    for ($i = 0; $i -lt 60; $i++) {
        & docker exec $Db pg_isready `
            -h 127.0.0.1 -U postgres -d eisc_m2 |
            Out-Host

        if ($LASTEXITCODE -eq 0) {
            $Ready = $true
            break
        }

        Start-Sleep -Seconds 2
    }

    if (-not $Ready) {
        throw 'PostgreSQL not ready.'
    }

    PsqlFile $Sql 'migration'

    PsqlFile 'tests/data/M2SchemaSmoke.sql' `
        'schema-smoke' `
        'M2_POSTGRESQL_SCHEMA_SMOKE_PASS'

    PsqlFile 'deploy/sql/provision-runtime-role.sql' `
        'runtime-role'

    PsqlFile 'tests/seed/DEMO-001.sql' 'seed'

    PsqlFile 'tests/data/M2SeedSmoke.sql' `
        'seed-smoke' 'M2_SEED_SMOKE_PASS'

    # Test-only LOGIN principal. Password is generated per run
    # and is never committed or used by the real application.

    $LoginSql = @"
CREATE ROLE eisc_m2_probe LOGIN
    NOSUPERUSER NOBYPASSRLS NOCREATEDB NOCREATEROLE
    PASSWORD '$Password';

GRANT eisc_runtime TO eisc_m2_probe;
"@

    $LoginSql | & docker exec -i $Db `
        psql -U postgres -d eisc_m2 -v ON_ERROR_STOP=1

    if ($LASTEXITCODE -ne 0) {
        throw 'Temporary runtime login provisioning failed.'
    }

    Write-Host "`n=== START ISOLATED MINIO ==="

    # MinIO shares PostgreSQL's network namespace.
    # Both services are reachable only on its loopback interface.

    Run 'docker' @(
        'run','-d',
        '--pull','never',
        '--network',"container:$Db",
        '--name',$Blobs,
        '-e',"MINIO_ROOT_USER=$BlobKey",
        '-e',"MINIO_ROOT_PASSWORD=$BlobSecret",
        '-e','MINIO_BROWSER=off',
        '-e','MINIO_UPDATE=off',
        $BlobImage,
        'server','/data','--console-address',':9001'
    ) | Out-Host

    $CreatedBlobs = $true

    $BlobMode = (
        Run 'docker' @(
            'inspect','--format',
            '{{.HostConfig.NetworkMode}}',$Blobs
        ) | Select-Object -Last 1
    ).Trim()

    if ($BlobMode -notmatch '^container:') {
        throw 'MinIO is not sharing an isolated namespace.'
    }

    $Ready = $false

    for ($i = 0; $i -lt 60; $i++) {
        $PreviousPreference = $ErrorActionPreference

        try {
            $ErrorActionPreference = 'Continue'
            $PSNativeCommandUseErrorActionPreference = $false

            & docker exec $Blobs curl -fs --max-time 3 `
                'http://127.0.0.1:9000/minio/health/ready' `
                2>&1 | Out-Null

            $ProbeExit = $LASTEXITCODE
        }
        finally {
            $ErrorActionPreference = $PreviousPreference
        }

        if ($ProbeExit -eq 0) {
            $Ready = $true
            break
        }

        Start-Sleep -Seconds 2
    }

    if (-not $Ready) {
        Write-Host "`n=== MINIO STARTUP DIAGNOSTICS ==="

        $PreviousPreference = $ErrorActionPreference

        try {
            $ErrorActionPreference = 'Continue'
            $PSNativeCommandUseErrorActionPreference = $false

            & docker logs --tail 100 $Blobs 2>&1 |
                Tee-Object -FilePath (
                    Join-Path $EvidenceDirectory 'minio-startup.txt'
                ) | Out-Host
        }
        finally {
            $ErrorActionPreference = $PreviousPreference
        }

        throw 'MinIO not ready after readiness window.'
    }

    PsqlFile 'tests/data/M3RevenueSchemaAcceptance.sql' `
        'revenue-schema' `
        'M3_REVENUE_SCHEMA_ACCEPTANCE_PASS'

    Write-Host "`n=== EXECUTE LIVE C# ACCEPTANCE ==="

    $Trace = Join-Path $EvidenceDirectory 'network.trace'

    if ($TraceLinux) {
        if (-not $IsLinux) {
            throw 'Linux socket tracing requires Linux.'
        }

        $PidValue = (
            Run 'docker' @(
                'inspect','--format',
                '{{.State.Pid}}',$Db
            ) | Select-Object -Last 1
        ).Trim()

        $Dotnet = (Get-Command dotnet).Source
        $User = (& whoami).Trim()

        $Interfaces = @(
            Run 'sudo' @(
                'nsenter','-t',$PidValue,'-n','--',
                'ip','-o','link','show'
            )
        )

        if (
            $Interfaces.Count -ne 1 -or
            $Interfaces[0] -notmatch ':\s+lo:'
        ) {
            throw 'Unexpected interface in isolated namespace.'
        }

        $Output = @(
            Run 'sudo' @(
                'nsenter','-t',$PidValue,'-n','--',
                'runuser','-u',$User,'--',
                'env',
                '-u','EISC_M5_BROWSER_EXCHANGE',
                '-u','EISC_M5_WEB_ROOT',
                "EISC_M5_AUTH_ONLY=$ModeValue",
                'DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE=true',
                "EISC_M2_DB_PASSWORD=$Password",
                "EISC_M2_BLOB_KEY=$BlobKey",
                "EISC_M2_BLOB_SECRET=$BlobSecret",
                'DOTNET_CLI_TELEMETRY_OPTOUT=1',
                'DOTNET_NOLOGO=1',
                'strace','-f','-qq','-s','256',
                '-e','trace=connect,sendto,sendmsg,sendmmsg',
                '-o',$Trace,
                $Dotnet,
                (Join-Path $Publish 'EI.Tests.Persistence.dll')
            )
        )

        Run 'python3' @(
            'tests/air-gap/check_trace.py',$Trace
        ) | Out-Host
    }
    else {
        # Windows development validation uses a Linux runtime
        # container in the same network namespace.
        $Output = @(
            Run 'docker' @(
                'run','--rm','--pull','never',
                '--network',"container:$Db",
                '--mount',"type=bind,source=$Publish,target=/app,readonly",
                '-e',"EISC_M2_DB_PASSWORD=$Password",
                '-e',"EISC_M2_BLOB_KEY=$BlobKey",
                '-e',"EISC_M2_BLOB_SECRET=$BlobSecret",
                '-e','DOTNET_CLI_TELEMETRY_OPTOUT=1',
                '-e',"EISC_M5_AUTH_ONLY=$ModeValue",
                '-e','DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE=true',
                $RunnerImage,
                'dotnet','/app/EI.Tests.Persistence.dll'
            )
        )
    }

    $Output |
        Tee-Object -FilePath (
            Join-Path $EvidenceDirectory 'live-adapters.txt'
        ) | Out-Host

    $ordinaryMarkers = @(
        'M2_SEED_FACTS_PASS',
        'M2_MINIO_ROUNDTRIP_PASS',
        'M2_SCOPED_REPOSITORY_PASS',
        'T02_PERSISTED_ACCEPTANCE_PASS',
        'T06_PERSISTED_ACCEPTANCE_PASS',
        'T09_PERSISTED_ACCEPTANCE_PASS',
        'M3_AUTHORIZATION_BALANCE_PASS',
        'M3_REVENUE_REPOSITORY_PASS',
        'M3_SHARED_SIBLING_ALLOCATION_PASS',
        'M4_MAF_DOCUMENTATION_PERSISTENCE_PASS',
        'M4_DISABLED_WORKER_PERSISTENCE_PASS',
        'T04_HTTP_MAF_PASS',
        'M4_E01_HTTP_MAF_PASS',
        'M4_HTTP_TLS_AUTHORIZATION_PASS',
        'M4_REVENUE_HTTP_HOLD_PASS',
        'M4_REVENUE_HTTP_RELEASE_PASS',
        'M4_REVENUE_HTTP_SUBMIT_PASS',
        'M4_REVENUE_HTTP_CORRECT_PASS',
        'M4_REVENUE_HTTP_REFRESH_PASS',
        'M4_HTTP_TASK_LIFECYCLE_PASS',
        'M4_HTTP_PLAN_PASS',
        'M4_HTTP_CONSENT_PASS',
        'M4_DOCUMENT_HISTORY_PASS',
        'M4_DOCUMENT_AUTHORIZATION_ISOLATION_PASS',
        'M4_T01_MAF_HTTP_PASS',
        'M4_T02_MAF_HTTP_PASS',
        'M4_T03_MAF_HTTP_PASS',
        'M4_T07_MAF_HTTP_PASS',
        'M4_OPERATIONAL_STAGE_ISOLATION_PASS',
        'M4_SPECIALIZED_TASK_CLOSURE_PASS',
        'M4_FIRST_VISIT_CORRECTION_REVIEW_PASS',
        'M4_STAFFING_ACTIONS_PASS',
        'M4_STAFFING_CORRECTION_REVIEW_PASS',
        'M4_REFERRAL_TASK_SCHEDULE_PASS',
        'M4_EVALUATION_FOLLOWUP_PASS',
        'M4_REFERRAL_ADMISSION_PASS',
        'M4_INITIAL_ASSIGNMENT_GUARD_PASS',
        'M4_ADMISSION_TO_REFERRAL_CLOCK_PASS',
        'M4_CHANGE_REQUEST_ROUTING_PASS',
        'M4_TRANSITION_PLANNING_PASS',
        'M4_PENDING_AUTHORIZATION_PRESERVATION_PASS',
        'M4_AUTHORIZATION_APPROVAL_PASS',
        'M4_AUTHORIZATION_BITEMPORAL_PASS',
        'M4_AUTHORIZATION_INSERT_GUARD_PASS',
        'M4_T10_APPROVED_CHANGE_PASS',
        'M4_PRIOR_VISIT_LINK_PASS',
        'M4_CPSE_NOTIFICATION_PASS',
        'M4_PACKET_CONSENT_BINDING_PASS',
        'M4_EI_CLOSURE_PASS',
        'M4_CLOSURE_HISTORY_PASS',
        'M4_CLOSED_CASE_GUARD_PASS',
        'M4_DURABLE_WORKFLOW_ADMISSION_PASS',
        'M4_DETERMINISTIC_WORKER_DISPATCH_PASS',
        'M4_WORKFLOW_INTERRUPTION_RECOVERY_PASS',
        'M4_WORKFLOW_REAUTHORIZATION_PASS',
        'M4_WORKFLOW_STALE_CLAIM_PASS',
        'M4_AUDIT_AGENT_BOUNDARY_PASS',
        'M4_ADMINISTRATIVE_BOUNDARIES_PASS',
        'M4_DEFERRED_EFFECT_ISOLATION_PASS',
        'M4_PRIVILEGED_REQUEST_REPLAY_PASS',
        'M4_CLOSED_CASE_APPROVAL_GUARD_PASS',
        'M4_CLOSED_CASE_STAGE_REPLAY_PASS',
        'M4_WORKFLOW_RECOVERY_LIMIT_PASS',
        'M4_ADMINISTRATIVE_JSON_GUARD_PASS',
        'M5_OPERATOR_PROVISIONING_PASS',
        'M5_ACCOUNT_LIFECYCLE_INVALIDATION_PASS',
        'M5_CREDENTIAL_REENROLLMENT_PASS',
        'M5_BROWSER_AUTH_PERSISTENCE_PASS',
        'M5_HTTPS_BROWSER_IDENTITY_PASS',
        'M5_HTTPS_BROWSER_CSRF_LOGOUT_PASS',
        'M5_BROWSER_HTTP_ACCEPTANCE_PASS',
        'M5_R31C2_CONDITIONAL_REQUIREMENTS_PASS',
        'M5_R35E_ALL_DOMAINS_EXPLICITLY_REVIEWED_PASS',
        'M5_R35E_SUCCESSOR_INVALIDATION_AND_HOLD_PASS',
        'M5_R35F_SOURCE_FINDINGS_REPLAY_AND_INVALIDATION_PASS',
        'M5_R35G_HUMAN_TEAM_CONCLUSION_REPLAY_PASS',
        'M5_R35H_MANUAL_PACKET_RECEIPT_BOUNDARY_PASS',
        'M5_R36_IFSP_AMENDMENTS_AND_RECURRING_REVIEWS_PASS',
        'M5_R37_TRANSITION_AND_CLOSURE_FOUNDATION_PASS',
        'M5_R37_TRANSITION_READINESS_AND_CLOSURE_GUARDS_PASS',
        'M5_R37_TRANSITION_AND_CLOSURE_PASS',
        'M5_PACKET_DOCUMENT_LIFECYCLE_PASS',
        'M5_EMERGENCY_ADMISSION_SECURITY_PASS',
        'M5_EMERGENCY_RESTRICTED_READ_AUDIT_PASS',
        'M5_EMERGENCY_TENANT_HISTORY_GUARD_PASS',
        'M5_EMERGENCY_REVOCATION_PASS',
        'M5_EMERGENCY_AUTOMATIC_EXPIRY_PASS',
        'M5_EMERGENCY_ACCOUNT_INVALIDATION_PASS',
        'M5_EMERGENCY_ACCESS_ACCEPTANCE_PASS',
        'M5_EMERGENCY_HOST_RESTART_PASS',         'M5_EMERGENCY_RECIPIENT_ROLE_LIFECYCLE_PASS',         'M5_EMERGENCY_RECIPIENT_CREDENTIAL_LIFECYCLE_PASS',         'M5_EMERGENCY_ISSUER_ROLE_LIFECYCLE_PASS',         'M5_EMERGENCY_ISSUER_CREDENTIAL_LIFECYCLE_PASS',         'M5_EMERGENCY_ISSUER_DISABLE_LIFECYCLE_PASS',         'M5_EMERGENCY_LIFECYCLE_ACCEPTANCE_PASS',
        'M5_REAL_QUEUE_PROJECTION_PASS',
        'M5_REAL_QUEUE_AUTHORIZATION_PASS',
        'M2_LIVE_ADAPTERS_PASS'
    )

    $workspaceMarkers = @(
        'M2_SEED_FACTS_PASS',
        'M5_OPERATOR_PROVISIONING_PASS',
        'M5_ACCOUNT_LIFECYCLE_INVALIDATION_PASS',
        'M5_CREDENTIAL_REENROLLMENT_PASS',
        'M5_BROWSER_AUTH_PERSISTENCE_PASS',
        'M5_HTTPS_BROWSER_IDENTITY_PASS',
        'M5_REAL_QUEUE_PROJECTION_PASS',
        'M5_REAL_QUEUE_AUTHORIZATION_PASS',
        'M5_COORDINATOR_CASE_SCOPE_PASS',
        'M5_COORDINATOR_INDEPENDENT_STAFFING_PASS',
        'M5_R32A_STAFFING_AUTHORITY_PASS',
        'M5_R32B_STAFFING_REPORTS_PASS',
        'M5_R32B3_CONCURRENT_OFFERS_PASS',
        'M5_R32C1_DELIVERY_REPORTS_PASS',
        'M5_R32C2_CONTINUITY_PASS',
        'M5_R32D1_TIMING_REPORTS_PASS',
        'M5_R32D2_INDEPENDENT_REVIEW_PASS',
        'M5_R32D2_REVIEW_PROJECTION_PASS',
        'M5_R32D3_MONTHLY_MONITORING_PASS',
        'M5_R32D4_OUTREACH_PASS',
        'M5_R32E_OPERATIONAL_ATTENTION_PASS',
        'M5_R32F_DISPOSITION_PROJECTION_PASS',
        'M5_COORDINATOR_CONTACT_FOLLOWUP_PASS',
        'M5_COORDINATOR_TASK_LIFECYCLE_PASS',
        'M5_COORDINATOR_MUTATION_SAFETY_PASS',
        'M5_EVALUATION_AUTHORIZATION_PASS',
        'M5_EVALUATION_BLOCKER_PASS',
        'M5_EVALUATION_CONSENT_SCOPE_PASS',
        'M5_EVALUATION_MUTATION_ISOLATION_PASS',
        'M5_EVALUATION_VERIFIED_EVIDENCE_PASS',
        'M5_MDE_CHECKLIST_PERSISTED_PASS',
        'M5_R31A_RESPONSIBILITY_PASS',
        'M5_R31B1_DURABLE_RESPONSIBILITY_PASS',
        'M5_R31B2_HTTP_RESPONSIBILITY_PASS',
        'M5_R31C1_EXPLICIT_COMPLETION_PASS',
        'M5_BILLING_AUTHORIZATION_PASS',
        'M5_BILLING_T04_PROJECTION_PASS',
        'M5_BILLING_T06_CORRECTION_PASS',
        'M5_BILLING_T09_REPLAY_PASS',
        'M5_BILLING_T05_HOLD_PASS',
        'M5_DRAFTING_AUTHORIZATION_PASS',
        'M5_DRAFTING_DISABLED_NO_WORK_PASS',
        'M5_RECOVERY_ISOLATION_PASS',
        'M5_RECOVERY_IMMUTABILITY_PASS',
        'M5_RECOVERY_DURABLE_REPLAY_PASS',
        'M5_RECOVERY_CONCURRENT_EXECUTION_PASS',
        'M5_RECOVERY_SETTLEMENT_SAFETY_PASS',
        'M5_HTTPS_BROWSER_CSRF_LOGOUT_PASS',
        'M5_EMERGENCY_ACCESS_ACCEPTANCE_PASS',
        'M5_BROWSER_HTTP_ACCEPTANCE_PASS'
    )

    $requiredMarkers = if ($WorkspaceOnly) {
        $workspaceMarkers
    }
    else {
        $ordinaryMarkers
    }

    foreach ($Marker in $requiredMarkers) {
        if ($Marker -cnotin @(
            $Output | ForEach-Object {
                ([string]$_).Trim()
            }
        )) {
            throw "Live acceptance marker missing: $Marker"
        }
    }

    if (-not $WorkspaceOnly) {
        Write-Host "`n=== EXECUTE DATABASE PROPERTY TESTS ==="



    PsqlFile 'tests/data/M2HistoryAcceptance.sql' `
        'history-property' `
        'M2_HISTORY_PROPERTY_PASS: 10000/10000'

    PsqlFile 'tests/data/M2TenantAcceptance.sql' `
        'tenant-fuzz' `
        'M2_TENANT_FUZZ_PASS: 1000/1000'
    }
}
finally {
    if ($CreatedBlobs) {
        & docker rm -f $Blobs | Out-Host

        if ($LASTEXITCODE -ne 0) {
            Write-Warning 'Temporary MinIO cleanup failed.'
        }
    }

    if ($CreatedDb) {
        & docker rm -f $Db | Out-Host

        if ($LASTEXITCODE -ne 0) {
            Write-Warning 'Temporary PostgreSQL cleanup failed.'
        }
    }
}
}

$workspaceEvidence = Join-Path $EvidenceDirectory 'workspace'

try {
    Invoke-IsolatedAcceptance $true $workspaceEvidence
}
finally {
    # Preserve workspace diagnostics at the canonical artifact
    # root, including on a workspace qualification failure.
    if (Test-Path -LiteralPath $workspaceEvidence) {
        Get-ChildItem -LiteralPath $workspaceEvidence -File |
            Where-Object {
                $_.Extension -in @('.txt','.json','.trace')
            } |
            ForEach-Object {
                $name = 'workspace-' + $_.Name

                if ($_.Extension -eq '.trace') {
                    $name += '.txt'
                }

                Copy-Item -LiteralPath $_.FullName `
                    -Destination (
                        Join-Path $EvidenceDirectory $name
                    ) -Force
            }
    }
}

Write-Host 'M5_R31_WORKSPACE_HTTP_PHASE_PASS' `
    -ForegroundColor Green

# Do not reuse workspace data for the ordinary regression.
Invoke-IsolatedAcceptance $false $EvidenceDirectory

Write-Host 'M5_R31_ORDINARY_REGRESSION_PHASE_PASS' `
    -ForegroundColor Green

# Preserve both real runner outputs. No marker synthesis.
$ordinaryLog = Join-Path $EvidenceDirectory 'live-adapters.txt'
$workspaceLog = Join-Path $workspaceEvidence 'live-adapters.txt'

if (-not (Test-Path -LiteralPath $ordinaryLog) -or
    -not (Test-Path -LiteralPath $workspaceLog)) {
    throw 'Both isolated runner outputs are required.'
}

Copy-Item -LiteralPath $ordinaryLog `
    -Destination (
        Join-Path $EvidenceDirectory 'ordinary-live-adapters.txt'
    )

Add-Content -LiteralPath $ordinaryLog `
    -Value "`n=== INDEPENDENT M5 WORKSPACE EXECUTION ===" `
    -Encoding UTF8

Get-Content -LiteralPath $workspaceLog |
    Add-Content -LiteralPath $ordinaryLog -Encoding UTF8

# Both phase traces were individually checked by the
# original strict detector. Retain a combined canonical
# trace as well so the existing CI artifact remains complete.

if ($TraceLinux) {
    $ordinaryTrace = Join-Path $EvidenceDirectory 'network.trace'
    $workspaceTrace = Join-Path $workspaceEvidence 'network.trace'

    foreach ($traceFile in @($ordinaryTrace,$workspaceTrace)) {
        if (-not (Test-Path -LiteralPath $traceFile) -or
            (Get-Item -LiteralPath $traceFile).Length -eq 0) {
            throw 'Missing or empty isolated phase socket trace.'
        }
    }

    Copy-Item -LiteralPath $ordinaryTrace `
        -Destination (
            Join-Path $EvidenceDirectory 'ordinary-network.trace.txt'
        )

    $targetStream = [IO.File]::Open(
        $ordinaryTrace,[IO.FileMode]::Append
    )

    try {
        $targetStream.WriteByte(10)

        $sourceStream = [IO.File]::OpenRead(
            $workspaceTrace
        )

        try {
            $sourceStream.CopyTo($targetStream)
        }
        finally {
            $sourceStream.Dispose()
        }
    }
    finally {
        $targetStream.Dispose()
    }

    Run 'python3' @(
        'tests/air-gap/check_trace.py',$ordinaryTrace
    ) | Out-Host
}

Write-Host 'M5_R31_SPLIT_ACCEPTANCE_PASS' `
    -ForegroundColor Green

    [ordered]@{
        FreshPostgreSqlMigration = $true
        SeedFacts = $true
        MinioRoundTrip = $true
        ScopedRepository = $true
        T02 = $true
        RevenueSchema = $true
        RevenueRepository = $true
        T06 = $true
        T09 = $true
        AuthorizationBalance = $true
        SharedSiblingAllocation = $true
        M4DocumentationPersistence = $true
        M4DisabledWorkerPersistence = $true
        T04HttpMaf = $true
        M4E01HttpMaf = $true
        M4HttpTlsAuthorization = $true
        M4RevenueHttpHold = $true
        M4RevenueHttpRelease = $true
        M4RevenueHttpSubmit = $true
        M4RevenueHttpCorrect = $true
        M4RevenueHttpRefresh = $true
        M4HttpTaskLifecycle = $true
        M4HttpPlan = $true
        M4HttpConsent = $true
        M4DocumentHistory = $true
        M4DocumentAuthorizationIsolation = $true
        M4T01MafHttp = $true
        M4T02MafHttp = $true
        M4T03MafHttp = $true
        M4T07MafHttp = $true
        M4OperationalStageIsolation = $true
        M4SpecializedTaskClosure = $true
        M4FirstVisitCorrectionReview = $true
        M4StaffingActions = $true
        M4StaffingCorrectionReview = $true
        M4ReferralTaskSchedule = $true
        M4EvaluationFollowup = $true
        M4ReferralAdmission = $true
        M4InitialAssignmentGuard = $true
        M4AdmissionToReferralClock = $true
        M4ChangeRequestRouting = $true
        M4TransitionPlanning = $true
        M4PendingAuthorizationPreservation = $true
        M4AuthorizationApproval = $true
        M4AuthorizationBitemporal = $true
        M4AuthorizationInsertGuard = $true
        M4T10ApprovedChange = $true
        M4PriorVisitLink = $true
        M4CpseNotification = $true
        M4PacketConsentBinding = $true
        M4EiClosure = $true
        M4ClosureHistory = $true
        M4ClosedCaseGuard = $true
        M4DurableWorkflowAdmission = $true
        M4DeterministicWorkerDispatch = $true
        M4WorkflowInterruptionRecovery = $true
        M4WorkflowReauthorization = $true
        M4WorkflowStaleClaim = $true
        M4AuditAgentBoundary = $true
        M4AdministrativeBoundaries = $true
        M4DeferredEffectIsolation = $true
        M4PrivilegedRequestReplay = $true
        M4ClosedCaseApprovalGuard = $true
        M4ClosedCaseStageReplay = $true
        M4WorkflowRecoveryLimit = $true
        M4AdministrativeJsonGuard = $true
        HistoryPairsPassed = 10000
        TenantProbesPassed = 1000
        NetworkMode = 'none'
        WorkspaceHttpAcceptance = $true
        OrdinaryRegressionAcceptance = $true
        IndependentSyntheticFixtures = $true
        EvaluationResponsibilityAcceptance = $true
        EvaluationCompletionAcceptance = $true
        ConditionalPacketAcceptance = $true
        LinuxSocketTraceVerified = [bool]$TraceLinux
    } |
        ConvertTo-Json |
        Set-Content `
            -LiteralPath (
                Join-Path $EvidenceDirectory 'acceptance.json'
            ) `
            -Encoding UTF8

    Write-Host "`nM2_LIVE_ACCEPTANCE_PASS" `
        -ForegroundColor Green

    Write-Host "Evidence: $EvidenceDirectory"
