# EISC — Early Intervention Service Coordinator

A single-agency workflow tool for New York City Early Intervention
coordinators, evaluators, supervisors and billers, designed to run without
internet access. Tracks one authorized service from referral through first
visit and preserves evidence for audit.

Built on **.NET 9** with **Microsoft Agent Framework**, **React** and
**PostgreSQL**, and deployed as **native Windows** processes. There is no
Docker, WSL or Linux container in the deployment path. **AI is off** and cannot
be enabled in this version. All data in the repository is synthetic.

## Status

| Milestone | Scope | Status |
|---|---|---|
| **M0** | Repository skeleton, CI, roadmap, prompt and schema registry | **Accepted and closed (#1, #2)** |
| M1 | Domain model, rule engine (deadlines, consent), T01/T03/T05/T07/T10 | **Accepted and closed (#4)** |
| M2 | Data layer, bi-temporal store, DEMO-001 seed | **Accepted and closed (#6, #7)** |
| M3 | Billing and revenue cycle, T04/T06/T09 | **Accepted and closed (#8, #9)** |
| M4 | Microsoft Agent Framework wiring (no LLM), T08 | **Accepted and closed (#10)** |
| M5 | Complete deterministic operational workflows and browser workspace | **Complete** per the roadmap; see [open conflicts](#known-documentation-conflicts) |
| M6 | Optional AI drafting against local Ollama, signed corpus, T11 | **Deferred; AI remains disabled in EISC.** A separate [synthetic drafting trial](docs/M17_DRAFTING_TRIAL.md) covers T11 |
| M6-D | Deterministic jurisdiction policy orchestration | **Complete** for the deterministic scope |
| M7 | Audit export, retention and parent inspection | **Complete** for the deterministic native Windows scope |
| WN | Native Windows deployment rewrite (supersedes W1) | **Complete** per the roadmap |
| M8 | Offline packaging, install/update/rollback, backup and restore | **Complete** per the roadmap, for the native Windows synthetic scope |
| M9-M16 | Persisted workspace, administration, database lifecycle, real workflows, hardening, acceptance | Planned; see the [post-M8 roadmap](docs/POST_M8_PRODUCT_ROADMAP.md) |

These statuses are the ones recorded in [docs/roadmap.md](docs/roadmap.md).
"Complete" refers to synthetic, deterministic qualification. It is not approval
for production data, real claims or real payments.

Most recent hosted CI evidence cited here: the
[run for `6aee52b`](https://github.com/dvdhtzr/EISC/actions/runs/51145931447)
passed all four Windows jobs, with 370 unit tests, 252 integration tests (2 skipped)
and an 82.7012% mutation kill rate against the required 80%.
Hosted CI is now started by hand only, so later commits are not checked automatically.
The same checks run locally, as described under [Build and test](#build-and-test).

M0 acceptance evidence: [PR #2](https://github.com/dvdhtzr/EISC/pull/2) and [all six passing CI jobs](https://github.com/dvdhtzr/EISC/actions/runs/48978775680).

M1 acceptance evidence: [PR #4](https://github.com/dvdhtzr/EISC/pull/4), [passing CI](https://github.com/dvdhtzr/EISC/actions/runs/48987646109), and a strict mutation kill rate of 81.6265%.

M4 acceptance evidence: [PR #10](https://github.com/dvdhtzr/EISC/pull/10),
[implementation PR CI](https://github.com/dvdhtzr/EISC/actions/runs/49104106048),
and [implementation main CI](https://github.com/dvdhtzr/EISC/actions/runs/49105342172).
39 unit tests, 244 integration tests, 88.4564% strict mutation
kill rate, live persistence, historical preservation, tenant
isolation and Linux socket tracing passed.

M6-D and M7 evidence: [M6-D scorecard](docs/M6D_FINAL_SCORECARD.md) and
[M7 scorecard](docs/M7_FINAL_SCORECARD.md). The M8 scorecard is a section of
[docs/roadmap.md](docs/roadmap.md), which also holds the full milestone
acceptance criteria.

## Repository layout

```
/src          .NET 9 solution: Domain, Rules, Data, Blobs, Agents, Api, Worker,
              Ingest, Export, Shared, and unit, integration and persistence tests
/web          React 18 + TypeScript + Vite frontend
/deploy       windows-native/ (PowerShell runtime, backup and release scripts),
              sql/ (runtime role grants, demo preparation), .env.example
/docs         Specification, roadmaps, scorecards, prompt and schema registry
/tests        Local CI script, acceptance fixtures, DEMO-001 seed, database,
              mutation, air-gap and browser harnesses
/.github      CI workflow, manual start only (build-dotnet, unit, integration, build-web)
```

`ei_review_harness.py`, the `EI_25_*.json` files and `/runs` belong to a separate
review experiment that does call a local Ollama endpoint. They are not part of the
application. See [README-EI-Review-Harness.md](README-EI-Review-Harness.md).

## Working on it

- Specification: [`docs/spec.md`](docs/spec.md). Its deployment sections predate the native Windows rewrite.
- Current plan, M19-M29: [`docs/DESIGN_GAP_CLOSURE_PLAN.md`](docs/DESIGN_GAP_CLOSURE_PLAN.md).
- Policy values and their approval: [`docs/M19_POLICY_VALUES.md`](docs/M19_POLICY_VALUES.md).
- Case documents, requests and their review: [`docs/M19_DOCUMENTS.md`](docs/M19_DOCUMENTS.md).
- Evidence for stages, intake and signed notes: [`docs/M19_EVIDENCE.md`](docs/M19_EVIDENCE.md).
- Staffing evidence and who may decide for the child: [`docs/M19_DECISION_MAKERS.md`](docs/M19_DECISION_MAKERS.md).
- Referral entry, identity check and admission: [`docs/M20_REFERRALS.md`](docs/M20_REFERRALS.md).
- Signed family plan: outcomes, services and first authorizations: [`docs/M21_FAMILY_PLAN.md`](docs/M21_FAMILY_PLAN.md).
- Consent, refusal and withdrawal for each service: [`docs/M21_CONSENT.md`](docs/M21_CONSENT.md).
- Evaluation packet: filing, review and which documents are needed: [`docs/M22_EVALUATION_PACKET.md`](docs/M22_EVALUATION_PACKET.md).
- Evaluation team, language, family's choice, findings and conclusion: [`docs/M22_FINDINGS.md`](docs/M22_FINDINGS.md).
- Evaluation visits, report details and where reports disagree: [`docs/M22_VISITS.md`](docs/M22_VISITS.md).
- Submitted, returned, accepted, distributed and delivered to the parent: [`docs/M22_SUBMISSION.md`](docs/M22_SUBMISSION.md).
- Change requests to the plan, their decision and the official change: [`docs/M23_CHANGES.md`](docs/M23_CHANGES.md).
- Plan reviews, progress reports and the follow-up of a withdrawn consent: [`docs/M23_FOLLOW_UP.md`](docs/M23_FOLLOW_UP.md).
- Start-status forms, provider leave, missed and make-up visits: [`docs/M23_SERVICE_VISITS.md`](docs/M23_SERVICE_VISITS.md).
- The notice to the parent and the 30 days for a written objection: [`docs/M24_TRANSITION_NOTICE.md`](docs/M24_TRANSITION_NOTICE.md).
- Each step from the transition conference to the preschool start: [`docs/M24_TRANSITION_STEPS.md`](docs/M24_TRANSITION_STEPS.md).
- Documents sent to the district, with permissions and receipts: [`docs/M24_TRANSITION_TRANSFER.md`](docs/M24_TRANSITION_TRANSFER.md).
- The closing reason, closure form and official exit: [`docs/M24_CLOSING_FACTS.md`](docs/M24_CLOSING_FACTS.md).
- Who can bill, and the payer route of each billing line: [`docs/M25_BILLING_AUTHORITY.md`](docs/M25_BILLING_AUTHORITY.md).
- Four release checks, the filing limit and relief: [`docs/M25_RELEASE_CHECKS.md`](docs/M25_RELEASE_CHECKS.md).
- The payer's decisions, corrections and route reviews: [`docs/M25_PAYER_OUTCOMES.md`](docs/M25_PAYER_OUTCOMES.md).
- Bank deposits matched to remittances, and each line's money: [`docs/M25_DEPOSITS.md`](docs/M25_DEPOSITS.md).
- One activity about several siblings, split between them: [`docs/M25_SIBLING_TIME.md`](docs/M25_SIBLING_TIME.md).
- Rates for evaluations and visits, and the modifier by ZIP code: [`docs/M26_CLAIM_RATES.md`](docs/M26_CLAIM_RATES.md).
- Delivered visits from signed session notes, and therapy providers: [`docs/M26_DELIVERED_VISITS.md`](docs/M26_DELIVERED_VISITS.md).
- Evaluation claims, one for each evaluation, with their holds: [`docs/M26_EVALUATION_CLAIMS.md`](docs/M26_EVALUATION_CLAIMS.md).
- Visit claims, one for each delivered visit from a session note, with their holds: [`docs/M26_VISIT_CLAIMS.md`](docs/M26_VISIT_CLAIMS.md).
- Claim steps, approval by a supervisor and release and submission by the biller: [`docs/M26_CLAIM_STEPS.md`](docs/M26_CLAIM_STEPS.md).
- Claim payments, payer decisions, remittances, deposits and the filing limit of claims: [`docs/M26_CLAIM_PAYMENTS.md`](docs/M26_CLAIM_PAYMENTS.md).
- Parent inspection requests, their due dates, deliveries and disputes: [`docs/M27_INSPECTION_REQUESTS.md`](docs/M27_INSPECTION_REQUESTS.md).
- Retention dates of each case and legal holds: [`docs/M27_RETENTION_HOLDS.md`](docs/M27_RETENTION_HOLDS.md).
- Amendment and destruction requests, and approving a disposal: [`docs/M27_AMENDMENT_DISPOSAL.md`](docs/M27_AMENDMENT_DISPOSAL.md).
- Carrying out a disposal, and the disposal register that travels with backups: [`docs/M27_DISPOSAL.md`](docs/M27_DISPOSAL.md).
- The exposure record: stopping access, the viewers, the report deadline and the receipts: [`docs/M27_EXPOSURE.md`](docs/M27_EXPOSURE.md).
- Encrypted backups, the backup key and the disk check: [`docs/M27_ENCRYPTED_BACKUPS.md`](docs/M27_ENCRYPTED_BACKUPS.md).
- Clean logs and addresses, and why EISC needs no expiring file links: [`docs/M27_CLEAN_LOGS.md`](docs/M27_CLEAN_LOGS.md).
- Assignment check, insurance and notices: [`docs/M20_ASSIGNMENT_CHECK.md`](docs/M20_ASSIGNMENT_CHECK.md).
- Family record: name corrections, address, caregivers and language: [`docs/M20_FAMILY_RECORD.md`](docs/M20_FAMILY_RECORD.md).
- Reviewer export of a case: [`docs/M18_REVIEWER_EXPORT.md`](docs/M18_REVIEWER_EXPORT.md).
- AI drafting trial on invented cases: [`docs/M17_DRAFTING_TRIAL.md`](docs/M17_DRAFTING_TRIAL.md).
- Milestone history and acceptance criteria: [`docs/roadmap.md`](docs/roadmap.md).
- Earlier plan, M9-M16: [`docs/POST_M8_PRODUCT_ROADMAP.md`](docs/POST_M8_PRODUCT_ROADMAP.md).
- Handoff prompt and working constraints: [`docs/POST_M8_HANDOFF_PROMPT.md`](docs/POST_M8_HANDOFF_PROMPT.md).
- Runtime scripts: [`deploy/windows-native/README.md`](deploy/windows-native/README.md).

## Local prerequisites

- Windows with PowerShell
- .NET SDK 9.0.321 or a later 9.0.3xx patch (pinned in `global.json`)
- Node.js 20.19 or later, or 22.12 or later (required by Vite 7)
- Native PostgreSQL for Windows, needed to run the application but not to build
  it or run the unit and integration tests. Some scripts look for it under
  `C:\Program Files\PostgreSQL`.

## Quick start

Run these in PowerShell from the repository root.

### Build and test

```powershell
dotnet restore src/EI.sln
dotnet build src/EI.sln
dotnet test src/EI.Tests.Unit/EI.Tests.Unit.csproj
dotnet test src/EI.Tests.Integration/EI.Tests.Integration.csproj

cd web
npm ci
npm run build
cd ..
```

To run every CI check, including the mutation gate, commit your changes first and use
the script below. Add `-SkipMutation` for a quicker, partial run.

```powershell
.\tests\Invoke-LocalCi.ps1
```

### Prepare the database

The setup scripts read `deploy/local-runtime/database-migrations.sql`. That file is
generated and ignored by Git, so a fresh clone must create it first:

```powershell
dotnet tool restore
dotnet ef migrations script --project src/EI.Data --output deploy/local-runtime/database-migrations.sql
```

Then check the prerequisites and initialize PostgreSQL. Set `$pgBin` to your
PostgreSQL `bin` directory, and choose your own passwords:

```powershell
$pgBin = 'C:\Program Files\PostgreSQL\16\bin'
$adminPassword = '<postgres administrator password>'
$runtimePassword = '<new password for the eisc_app role>'

.\deploy\windows-native\Test-WindowsNativePrerequisites.ps1 -PostgresBin $pgBin
.\deploy\windows-native\Initialize-EiscPostgres.ps1 -PostgresBin $pgBin -AdminPassword $adminPassword -RuntimePassword $runtimePassword
```

### Start the synthetic demo

The demo needs the web build and the generated migration file from the previous steps.
It uses its own `eisc_demo` database, so prepare that once, with the variables set above:

```powershell
.\deploy\windows-native\Initialize-EiscDemoDatabase.ps1 -PostgresBin $pgBin -AdminPassword $adminPassword -RuntimePassword $runtimePassword
```

The `eisc_app` password is shared by every EISC database on the server, so use the same
one each time. Then start the demo:

```powershell
.\deploy\windows-native\Start-EiscDemo.ps1 -RuntimePassword $runtimePassword
```

Open `http://127.0.0.1:5080/queue` and sign in with `demo` / `demo`. To stop it:

```powershell
.\deploy\windows-native\Stop-EiscRuntime.ps1
```

Demo Mode reads and saves synthetic DEMO-001 data in PostgreSQL, but it bypasses normal
authentication. The API refuses to start in Demo Mode unless it is bound to `127.0.0.1`
with a loopback origin, synthetic data mode and a database labelled as demo
([details](docs/M15_INSTALLATION_SEPARATION.md)). Never use it with real data.

For the API and worker outside Demo Mode, backups and offline releases, see
[`deploy/windows-native/README.md`](deploy/windows-native/README.md).

## Air-gap design

EISC is designed to run without calling the public internet:

1. The API, worker, PostgreSQL and blob store all run on the local machine. The
   supplied start scripts bind the API to `127.0.0.1` and connect to PostgreSQL there.
2. The API serves the browser workspace from local files.
3. No model runtime, model weights or container images are bundled or contacted.

[`tests/air-gap/Test-WindowsAirGap.ps1`](tests/air-gap/Test-WindowsAirGap.ps1) samples
the TCP connections of one running process and fails if it sees a non-loopback remote
address. It observes connections and does not block them, so use Windows Firewall or
network controls if you need enforcement:

```powershell
.\tests\air-gap\Test-WindowsAirGap.ps1 -ProcessId <API or worker process ID>
```

The [native rewrite plan](docs/WINDOWS_NATIVE_REWRITE_PLAN.md) records that native
air-gap evidence passed, but the evidence file is not in the repository and the current
CI workflow has no air-gap job. The earlier Linux socket-trace results are historical.
The `air_gap: true` value from `/status` is a fixed value, not a live measurement.

Building needs access to NuGet and npm. `New-EiscRelease.ps1` packages source files and
scripts into a ZIP with SHA-256 checksums. The bundle does not include PostgreSQL, the
.NET SDK, NuGet packages, the web build or the generated migration file, so provide
those separately on an offline machine.

## AI status

AI is **off**. `Features:AiEnabled` is `false` in `src/EI.Api/appsettings.json`, and the
API and worker refuse to start if it is set to `true`. The administrative API also
rejects attempts to enable it. Case workflows use deterministic rules and make no model calls.

Model-backed drafting (M6) is deferred, and M9-M16 keep AI off. Enabling it would need
a new explicit scope decision. The AI-off acceptance scenario is T08 in
[`tests/acceptance/EI_Synthetic_Cases.json`](tests/acceptance/EI_Synthetic_Cases.json).

## Known documentation conflicts

These are recorded here rather than resolved by assumption:

- **M5 closeout.** The roadmap table marks M5 complete and qualified, but later sections
  of the same file and [M5_FINAL_CLOSEOUT.md](docs/M5_FINAL_CLOSEOUT.md) say the R4
  demonstration and R5 final qualification are still pending. No separate R4 or R5
  evidence record is in `docs`.
- **M8 gates.** The roadmap requires green CI, but the mutation gate failed in the M8
  closing commit's CI run (`8fbfd45`). It has passed on `main` since `6aee52b`. The
  roadmap's required `air-gap` and `compose-config` jobs no longer exist.
- **M7 and M8 scope.** The roadmap's original criteria include an indexed PDF export, a
  signed release archive and encrypted backups. The [reviewer export](docs/M18_REVIEWER_EXPORT.md)
  now covers the PDF. The scorecards and scripts describe
  an unsigned ZIP with checksums, and plain database and blob backups.
- **Windows migration.** [WINDOWS_NATIVE_REWRITE_PLAN.md](docs/WINDOWS_NATIVE_REWRITE_PLAN.md)
  is headed "implementation not started" but ends by calling the native path
  release-ready. [WINDOWS_ONLY_PLATFORM_MIGRATION.md](docs/WINDOWS_ONLY_PLATFORM_MIGRATION.md)
  is still headed as replanned.
- **Older deployment text.** `docs/spec.md` and the early roadmap milestones still describe
  Docker Compose, MinIO and Ollama containers.

## License

TBD.
