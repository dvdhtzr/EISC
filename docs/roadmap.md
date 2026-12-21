# EISC Implementation Roadmap

Companion to [`spec.md`](spec.md). Every milestone is one feature branch and one PR against `main`. A milestone cannot merge until every exit criterion passes in CI, including the `air-gap` job.

## Status

| Milestone | Scope | Branch | Status |
|---|---|---|---|
| M0 | Repository skeleton, CI, prompt + schema registry, roadmap | `claude/m0-skeleton`; `fix/m0-baseline` | **Accepted and closed (#1, #2)** |
| M1 | Domain model, rule engine (deadlines, consent) | `claude/m1-rules` | **Accepted and closed (#4)** |
| M2 | Data layer, bi-temporal store, DEMO-001 seed | `claude/m2-data` | **Accepted and closed (#6)** |
| M3 | Billing and revenue cycle | `claude/m3-billing` | **Accepted and closed (#8)** |
| M4 | Microsoft Agent Framework wiring (no LLM) | `claude/m4-maf` | **Accepted and closed (#10)** |
| M5 | Complete deterministic operational workflows | `claude/m5-ui` | **Complete and qualified** |
| M6 | Optional AI drafting against local Ollama | `claude/m6-drafting` | **Deferred; AI remains disabled** |
| M7 | Audit export, retention, parent inspection | `claude/m7-audit` | Complete — deterministic native Windows scope |
| M8 | Packaging, backup and air-gap release bundle | `claude/m8-release` | **Complete — native Windows qualified** |
| W1 | Windows-only platform migration and requalification | `codex/windows-only-platform` | Superseded by native Windows rewrite |
| WN | Native Windows deployment rewrite | `codex/windows-native-rewrite` | **Complete and release-ready** |
| M6-D | Deterministic jurisdiction policy orchestration | `codex/deterministic-policy-packs` | **Complete for deterministic scope; scorecard recorded** |

## Acceptance-test coverage by milestone

| Test | Brief page | Milestone |
|---|---|---|
| T01 — referral clock stays tied to referral | 22 | M1 |
| T02 — first-visit task open while services independent | 22 | M2 |
| T03 — missing signed health evidence blocks packet | 22 | M1 |
| T04 — 5 events, 16 min, 2 SC units, $38.18 | 22 | M3 |
| T05 — day on hold without verified interval | 22 | M1 |
| T06 — correction preserves $38.18 and flags $19.09 | 22 | M3 |
| T07 — written opt-out blocks CPSE notification | 22 | M1 |
| T08 — AI off means zero model calls | 22 | M4 |
| T09 — retransmits collapse to one event + one posting | 22 | M3 |
| T10 — parent-signed reduction does not alter authorization | 22 | M1 |
| T11 — draft with contradiction is blocked in review | 28 | M6 |

---

## M0 — Repository skeleton and CI

**Branch:** `claude/m0-skeleton`; corrective branch `fix/m0-baseline`.

**Baseline remediation (approved 2026-12-12):** [PR #1](https://github.com/dvdhtzr/EISC/pull/1) merged before CI passed. Fix the Worker hosting dependency, commit a real npm lockfile, remove the web egress network, remove the unsolicited Ollama health probe, and enforce the air-gap in a private IPv4/IPv6 network namespace with socket-attempt detection and compose topology checks. No acceptance criteria were waived. Attribution for ChatGPT work is accurately recorded as ChatGPT (OpenAI), not Claude.

**Formal acceptance (2026-12-12):** User approved closure after local validation passed and all six required CI jobs passed on corrective [PR #2](https://github.com/dvdhtzr/EISC/pull/2), head `01e3cc9de5555e6b2b8b2cb3d83489531e77f13c`, [CI run 48978775680](https://github.com/dvdhtzr/EISC/actions/runs/48978775680). Merged into main as `0617eac0dd6c807bbdeec3c48164de9a9d928c48`. T01-T11 remain intentionally skipped in M0; runtime connectivity and T08 end-to-end behavior are not claimed as validated. M1 is authorized under its existing acceptance criteria.

**Scope:**
- `src/EI.sln` with 10 project stubs (`EI.Domain`, `EI.Rules`, `EI.Data`, `EI.Blobs`, `EI.Agents`, `EI.Api`, `EI.Worker`, `EI.Ingest`, `EI.Export`, `EI.Shared`) plus `EI.Tests.Unit` and `EI.Tests.Integration`.
- `web/` Vite + React + TypeScript skeleton with five stub routes (`/queue`, `/cases/:id/coordinator`, `/cases/:id/evaluation`, `/billing/lines/:id`, `/cases/:id/ai/drafts/:draftId`).
- `deploy/docker-compose.yml` (internal-only network; only `web` publishes a port) + `.env.example` + Dockerfiles.
- `docs/spec.md`, `docs/roadmap.md` (this file), `docs/HANDOFF_PROMPT.md`.
- `src/EI.Agents/Prompts/drafting.v1.md` — locked drafting prompt template.
- `src/EI.Agents/Schemas/drafting.v1.json` — locked output JSON schema from brief p. 21.
- `tests/acceptance/EI_Synthetic_Cases.json` — DEMO-001 seed shell covering T01–T11.
- `src/EI.Tests.Integration/AcceptanceTests.cs` — one `[Fact]` per T01–T11, each `[Skip]`ped with the milestone that will implement it.
- `.github/workflows/ci.yml` with jobs: `build-dotnet`, `unit`, `integration`, `air-gap`, `build-web`, `compose-config`.
- Root `README.md`: install, agency onboarding, AI on/off, air-gap guarantee.

**Acceptance criteria:**
- `dotnet build src/EI.sln -c Release` succeeds.
- `cd web && npm ci && npm run build` succeeds.
- `docker compose -f deploy/docker-compose.yml --env-file deploy/.env.example config` validates.
- No service in compose declares an external port except `web`, and that port binds to `127.0.0.1`.
- All T01–T11 acceptance tests exist as `[Skip]`ped `[Fact]`s with a milestone reference in the skip reason.
- CI green on `build-dotnet`, `unit`, `integration`, `air-gap`, `build-web`, `compose-config`.

## M1 — Domain model and rule engine (deadlines, consent)

**Formal acceptance (2026-12-12):** User authorized M1 closure following successful local and CI qualification. [PR #4](https://github.com/dvdhtzr/EISC/pull/4), head `09f10facba523d3e56e9bd12fb915a6869da3898`, passed all six required jobs in [CI run 48987646109](https://github.com/dvdhtzr/EISC/actions/runs/48987646109). Merged as `08297de65be72d71ec2d7e3ed2a006e781fe8a20` and independently validated in [main CI run 48989019191](https://github.com/dvdhtzr/EISC/actions/runs/48989019191).

T01, T03, T05, T07 and T10 passed, together with 39 unit tests. Stryker.NET 4.16.0 achieved 271/332 actual mutant kills (81.6265%, required 80%). Local and PR CI results agreed. Eight compile-error mutants were separately reported. The billing interval instrumentation issue was resolved. No acceptance criteria were waived.

M2 is authorized to begin after the documentation closeout is merged and final main CI passes.


**Qualification method:** Stryker.NET 4.16.0 is pinned as a development-only local tool. The entire EI.Rules project is mutated against the unit and integration suites. The strict aggregate kill rate is actual killed mutants divided by valid mutants, including survivors, uncovered mutants and timeouts in the denominator. Non-compiling mutants are reported separately. The specific automatic Stryker block-already-covered filter is recognized, but its ignored mutants remain in the denominator as non-killed. Any other ignored or unresolved status fails qualification. Every required rule module must produce testable mutants. A minimum of 80% actual kills is required without rounding up. The existing CI unit job enforces the gate on a Windows runner following Stryker 4.16.0 test discovery failure on Linux (CI run 48986644299). All other CI jobs, including integration and air-gap enforcement, remain on Linux. The mutation threshold, rule scope, tool version and test suites are unchanged. Runtime dependencies and the air-gap job remain unchanged.

**Contract refinements:** Transition eligibility inputs are consumed directly from the applicable policy JSON. Authorization approval is bound to the exact verified parent-signed request. Billing counts cannot be negative; audit hashes must be canonical SHA-256 values. These changes do not implement M2 persistence or M3 billing calculations.


**Implementation decisions:** Calendar clocks consume dated, versioned policy snapshots. NYC service-start and state outside-limit clocks retain distinct anchors and results; the earliest applicable action is surfaced. CPSE eligibility bands and late-referral cutoffs are explicit inputs, not inferred defaults. Synthetic policy examples are not approved production policy. Consent has explicit service scope; M2 must retain that scope in its persistence mapping. An unverified recorded opt-out holds notification pending evidence resolution without blocking unrelated transition work. A parent-signed change alone cannot replace an authorization; a verified, known and effective approval is required. Existing authorization snapshots are preserved.

The M1 domain and rule implementation does not authorize any workflow write, notification, billing submission, or model invocation. Cross-record persistence invariants, account authentication, and billing computation remain within their scheduled later milestones.

**Branch:** `claude/m1-rules`

**Scope:**
- `EI.Domain`: entities, value objects, invariants per spec §4.1 (no I/O).
- `EI.Rules`: pure functions for deadlines (p. 5), dual clocks (p. 7), transition windows (p. 11), consent scope (pp. 3, 10).
- `EI.Shared`: concrete `ITimeProvider` with configurable IANA zone; hashing utilities.
- In-memory fixtures (no DB yet).

**Acceptance criteria:**
- T01, T03, T05, T07, T10 unblocked and passing against in-memory fixtures.
- Mutation testing on rule modules achieves ≥80% kill rate.
- `EI.Domain` and `EI.Rules` have **no** reference to `EI.Agents` (enforced by a tests-only reflection check).
- Daylight-saving boundary test: a referral on 2026-11-01 computes day-45 correctly across the US DST transition.

## M2 — Data layer, bi-temporal store, seed

**Formal acceptance (2026-12-12):** User authorized merging and closing M2 following successful consolidated local qualification and all six required CI jobs. [PR #6](https://github.com/dvdhtzr/EISC/pull/6), head `acd46fa02953fcae110a3e77f949090ee1453ddd`, passed [CI run 48997393323](https://github.com/dvdhtzr/EISC/actions/runs/48997393323). Merged as `a4fd825dff09db776b4211f32873dcbf1fc2414c` and qualified in [main CI run 48998663691](https://github.com/dvdhtzr/EISC/actions/runs/48998663691).

All prescribed M2 gates passed, including T02, fresh PostgreSQL migration and seed, live repository and MinIO acceptance, audit-chain verification, 10,000 randomized history pairs, 1,000 tenant-isolation probes, Linux socket tracing and the strict M1 mutation regression gate. No acceptance criteria were waived.

M3 is authorized to begin after this documentation closeout is merged and final main CI passes.

**Implementation sequence:** M2.1 establishes EF Core 9, core persistence mappings and event history migrations. M2.2 completes the remaining section 4.1 tables, MinIO storage, audit chain, scoped repositories and DEMO-001 seed. M2.3 performs the complete fresh-container, T02, 10,000-pair historical-preservation and tenant-isolation acceptance gates. These are implementation batches, not separate milestones.

**Persistence decisions:** Immutable domain records remain separate from EF persistence rows. Agency-scoped composite relationships prevent cross-case correction and closing-evidence links. PostgreSQL row-level security policies deny access when the agency context is absent. Runtime database principals must be non-superusers without BYPASSRLS and without schema administration rights. A session agency setting is not itself an authentication mechanism; trusted configuration and scoped repository authorization remain mandatory.

Events cannot be updated, deleted or truncated. Corrections are new rows with strictly later system-known timestamps and one successor per predecessor. The two-argument effective_as_of function selects versions visible at a known-time cutoff and preserves their independent business-effective timestamps.

**M2.2a relational implementation:** All section 4.1 tables are mapped through EF Core 9, together with blob metadata. Plan, consent, authorization and policy records use versioned primary keys. Billing lines retain the precise authorization version. Consent and first-visit tasks are service-scoped. PostgreSQL enforces tenant filtering, historical-record immutability and audit predecessor hashes.

The audit chain serializes inserts with an agency-specific transaction lock and computes canonical SHA-256 hashes within PostgreSQL. External trusted audit checkpoints and protection against privileged database administrators remain separate concerns; the chain is tamper-evident, not tamper-proof.

Generated migrations and a non-superuser security smoke test passed against a disposable PostgreSQL 16 container with network mode none. This smoke test is not the full M2 acceptance suite.

**M2.2b implementation:** A scoped event repository verifies the install agency, active coordinator account, explicit case assignment and approved purpose. Event appends use transactional idempotency receipts, expected predecessor versions and audit records. A PostgreSQL trigger assigns authoritative runtime known-time timestamps. Runtime database roles receive limited read and insert permissions; owner and privileged connections are rejected by the repository.

The local MinIO adapter uses content-addressed SHA-256 objects, verifies downloaded bytes, rejects unapproved endpoints, disables HTTP proxies and redirects, and restricts signed read links to original and export objects. The bounded-memory implementation supports objects up to 16 MiB. No blob operation is exposed through an API.

DEMO-001 SQL seed preserves the original acceptance fixture and explicit synthetic scenario variations. Synthetic users are disabled. Monetary values are fixture facts, not M2 billing calculations. MinIO seed objects must be provisioned and verified by the live acceptance harness before database blob references are treated as complete.

Fresh database migrations, runtime-role provisioning and the relational seed smoke test passed locally.

**MinIO dependency correction (2026-12-12):** The original public MinIO Docker Hub image is unavailable. The acceptance harness and Compose configuration now use an EISC-built image from the pinned upstream Community Edition source release `RELEASE.2025-10-15T17-29-55Z`, which includes the fix for CVE-2025-62506. See https://github.com/minio/minio/releases/tag/RELEASE.2025-10-15T17-29-55Z.

Image construction and dependency acquisition occur during development and CI only. Runtime containers remain network-isolated. Offline deployments must receive the prebuilt image through the release bundle. No anonymous third-party MinIO image mirror is authorized.

The upstream Community Edition repository is archived. Production suitability, ongoing vulnerability management, source/license compliance, reproducible image provenance and signed offline distribution remain explicit release concerns. Successful synthetic acceptance does not establish production suitability.

**M2.3 consolidated local qualification (2026-12-12):** The mandatory live persistence harness passed fresh PostgreSQL migration, least-privilege role provisioning, synthetic seed verification, all four seed blob objects, MinIO upload and verified fetch, signed-link expiry, scoped event repository authorization, transactional idempotency, correction history and audit-chain verification.

T02 passed against persisted DEMO-001 service and task state. The database property suite passed all 10,000 randomized original/correction pairs, preserving complete historical snapshots. Tenant fuzzing passed 1,000 bogus agency identifiers against all 17 data and fixture tables and the historical query function.

The ordinary regression suites passed 39 unit tests and 31 integration tests. Five acceptance placeholders remain intentionally skipped for M3, M4 and M6. T02 is now executed by the mandatory live persistence harness rather than an in-memory placeholder.

PostgreSQL and MinIO ran in a shared network-none namespace without published ports. Windows local qualification, Linux socket-traced CI qualification and the existing strict M1 mutation gate passed before merge.

The source-built MinIO image reports DEVELOPMENT.GOGET version branding. The image release label and pinned build input identify the intended upstream version but do not independently establish binary provenance. Production security maintenance, licensing, reproducible provenance and signed distribution remain release blockers.

**Open safeguards:** Local persistence qualification has passed within the implemented coordinator event scope. Remote Linux socket-traced acceptance and the M1 mutation regression gate passed. No production endpoint, real-user authentication boundary or workflow orchestration has been enabled. Broader role and record authorization, deployment credential provisioning, production blob access controls, and release security requirements remain subject to their scheduled milestones.


**Branch:** `claude/m2-data`

**Scope:**
- `EI.Data`: EF Core 9 `DbContext`, migrations for every table in spec §4.1.
- Append-only `event` table with `bt_effective_at` + `st_known_at`; `effective_as_of(case_id, ts)` SQL function.
- `EI.Blobs`: MinIO adapter (upload, fetch, hash, signed link).
- `tests/seed/DEMO-001.sql` — full synthetic case covering every T.
- `audit_event` tamper-evident chain with `prev_hash`.

**Acceptance criteria:**
- Fresh container → migrate → seed → every T01–T11 fact is queryable.
- T02 passes.
- Property test: 10 000 randomized `(insert, correct)` pairs preserve the "sent version intact" invariant (p. 15).
- Tenant-isolation fuzz test asserts no row ever leaks across a bogus `agency_id`.

## M3 — Billing and revenue cycle

**Formal acceptance (2026-12-12):** The user authorized merging
and formally closing M3 after all prescribed local and CI acceptance
gates passed.

- Implementation PR: https://github.com/dvdhtzr/EISC/pull/8
- Accepted implementation head: ca6bc53dc4e6670b9c0e2b8d0605b4f9064fee00
- Implementation PR CI: https://github.com/dvdhtzr/EISC/actions/runs/49013226136
- Implementation merge: 5d3469fc737cedfc2f64c32ccd7417d9e76f5167
- Implementation main CI: https://github.com/dvdhtzr/EISC/actions/runs/49015531582

All six mandatory implementation PR and merged-main CI jobs passed.
No acceptance criteria were waived.

**Consolidated qualification:**

- 39 unit tests passed.
- 230 ordinary integration tests passed.
- T04: five source events, 16 counted minutes, two service-coordination
  units, 38.18 USD, zero speech visits.
- T06: original paid amount of 38.18 USD preserved;
  19.09 USD flagged for correction review.
- T09: exactly one recorded event and one payment posting,
  with durable replay and conflicting retransmission detection.
- Concurrent submission and payment retransmission passed.
- Shared sibling allocation: one 18-minute elapsed interval
  apportioned as two nine-minute contributions.
- Missing allocation membership held the calculation.
- Authorization balance enforcement passed.
- Immutable pre-submission recalculation history passed.
- Live PostgreSQL and MinIO acceptance passed.
- Audit-chain integrity passed.
- Historical preservation: 10000/10000.
- Tenant isolation: 1000/1000.
- Linux socket-traced air-gap qualification passed.

**Strict mutation qualification:** Stryker.NET 4.16.0 initially
reported 490/745 actual kills (65.7718%). A coordinated test-only
remediation raised the accepted local result to 659/745 actual
kills (88.4564%), exceeding the unrounded 80% threshold.
The remediation commit was ca6bc53dc4e6670b9c0e2b8d0605b4f9064fee00.
Production source, mutation methodology, denominator and threshold
were unchanged. Both M3 rule modules remain mandatory in the
mutation gate. The independent CI mutation gate passed.

**Retained safeguards:** The financial repository does not authorize
real claim transmission, payment initiation, automatic refunds,
unauthorized reversals or production signature verification.
Verified-evidence ingestion remains a separate privileged trust
boundary. Synthetic rates and policy terms are not approved
production reimbursement policy. Ambiguous legacy balances and
unresolved authorization-version opening balances fail closed.
Previously submitted and paid records remain immutable.

Existing MinIO security maintenance, licensing, reproducible binary
provenance, production suitability and signed offline distribution
requirements remain release blockers. Synthetic acceptance does not
establish regulatory compliance or production readiness.

M4 is authorized under its existing roadmap and specification.
Begin only after the documentation closeout PR is merged and
all six final main CI jobs pass.

**Branch:** `claude/m3-billing`

**Coordinated implementation batches:**

1. M3.1: deterministic billing calculations and T04.
2. M3.2: revenue-cycle transitions and correction review.
3. M3.3: transactional persistence, snapshots, balances, idempotency and audit.
4. M3.4: consolidated qualification and formal closure.

M3.1 reuses CaseSnapshot, PolicyRule, AgencyTimeProvider and
BillingHoldRules. Billing policy and rate snapshots are explicit inputs.
Verified duplicate resolution and allocation evidence are required.
Unresolved overlaps, unspecified unit bands and fractional minutes
without an applicable policy hold the calculation. Held calculations
return no releasable financial amount or units.

Synthetic rates, eligibility terms and local-midnight splitting rules
are acceptance inputs, not production policy approval. Cross-case
sibling allocation consistency, authoritative evidence binding,
authorization balances, and transactional financial effects remain
M3.2/M3.3 responsibilities.

M3.1 focused verification passed (40 tests), local implementation
commit 2d23f79d858939cf2976a81ba21dbd6712da0012.

M3.2 introduces immutable deterministic revenue-line transitions:
validate, hold, release, submit, record remittance, reconcile and
create separate signed-correction review records.

Eligibility is rechecked before release and submission. The proposed
authorization balance effect is explicit but is not persisted by the
pure rules. Submitted amounts and recorded payments remain unchanged
when a correction is created.

Payment identity conflicts produce a review result without a second
financial effect. Durable request identities, transactional concurrency,
actor authorization, authoritative evidence resolution, and global
remittance uniqueness remain M3.3 responsibilities.

The T06 correction inputs explicitly describe a synthetic variant of
DEMO-001. They do not establish a production correction policy.
Fractional computed minutes cannot enter the integer-minute billing
record without a separately authorized representation policy.

M3.2 focused verification passed (31 tests), local implementation
commit 59308bf6e48e8180a47c9f95f736ffae2b8a51c7.

M3.3 is implemented in two coordinated batches:

- M3.3A: immutable revenue schema, exact policy and rate references,
  correction lineage, request identities, payment postings, unit
  consumption, restricted evidence registry, RLS, and live schema tests.
- M3.3B: scoped transactional repository executing M3.1/M3.2 rules
  against persisted facts; authoritative evidence lookup; role,
  assignment and purpose enforcement; durable T06 and T09.

The existing billing_line and authorization histories are protected
against modification. Authorization consumption is recorded separately,
not by mutating the authorization version. Legacy financial records
with an ambiguous opening balance require explicit reconciliation.

Revenue history tables are explicitly SQL-managed, following the
existing synthetic_fixture migration pattern. The EF entity model
is unchanged. Runtime evidence insertion is deliberately prohibited.

The original DEMO-001 seed financial history remains intact.
The embedded JSON is synchronized with the extended acceptance fixture,
and synthetic rate and policy snapshots are persisted explicitly.

M3.3A live schema qualification passed, including the isolated PostgreSQL/MinIO harness, financial constraints, 10000 history pairs, and 1000 tenant probes. M3.3B implements the scoped transactional revenue repository.
Commands contain identifiers, operation, expected revision and request
identity, never caller-supplied financial amounts or verification flags.

The repository resolves case/service-bound evidence, requires a biller
account with a current billing assignment, replays immutable rule inputs,
rechecks current calculation and eligibility before submission, and
commits financial revisions, unit consumption, remittance postings,
request receipts and the existing audit chain atomically.

Pre-submission calculation refresh preserves earlier revisions.
Submitted lines cannot be recalculated in place.

Signed correction and event/payment retransmission acceptance execute
against live PostgreSQL and MinIO. The top-level T06 and T09 placeholders
are replaced by mandatory live persistence acceptance, following T02.

Evidence registry insertion remains a separate privileged trust boundary.
The synthetic fixture simulates authorized verification; it is not a
production signature-validation or evidence-ingestion implementation.

Cross-case sibling allocations require explicit shared evidence,
matching elapsed intervals, distinct children, complete membership,
and exact allocation totals. Ambiguous multiple-case histories for the
same child and unreconciled authorization-version opening balances fail
closed. Competing applicable policy versions require review.

M3.3B live repository qualification passed, including durable T06 and T09, concurrent submission and payment retransmission, authorization balance enforcement, pre-submission recalculation history, audit integrity, and retained M2 acceptance. M3.4 consolidated qualification candidate includes mandatory live
shared-sibling allocation acceptance. Incomplete shared membership
must hold; complete equal allocation divides one 18-minute interval
into two nine-minute contributions without duplicate elapsed time.

Both new M3 rule modules are explicitly required in the existing
strict mutation report. The pinned tool, denominator, automatic-filter
treatment, and unrounded 80% threshold remain unchanged.

M3.4 consolidated qualification passed. The user authorized closure
after all six mandatory implementation PR CI jobs passed.
The formal acceptance record above documents the verified evidence.

**Scope:**
- `EI.Rules` billing module: minute grouping, unit calc (6–15→1, 16–30→2, 31–45→3), prorate, exclude duplicates, hold unresolved overlaps (p. 13).
- `EI.Rules` revenue module: validate / hold / release / submit / correct transitions (p. 14).
- `billing_line` snapshot of rate and policy version.

**Acceptance criteria:**
- T04, T06, T09 pass.
- Golden-file test for the p. 13 worked example reproduces exactly 16 min, 2 units, $38.18.
- Correction scenario (p. 15) preserves $38.18 paid and flags $19.09 for review.

## M4 — Microsoft Agent Framework wiring (no LLM)

**Branch:** `claude/m4-maf`

**Approved specification clarification (2026-12-12):**
Typed deterministic MAF executors, explicit tool references,
versioned instructions and locked JSON input/output contracts
are the approved non-model agent implementation pattern.
Model-facing MAF function tools remain an M6 requirement.

The user approved allocating complete signed offline corpus
installation to M6, before model-backed drafting qualification,
with release verification in M8.

The M4 audit endpoint performs authorized integrity preflight;
full packet construction, manifests and release remain in M7.

All original authentication, transaction, replay, audit,
historical preservation, tenant-isolation and local-only
execution requirements remain unchanged.

**Implementation and residual compliance checkpoint:**
`01f5d09e6e90d611efd18e0c3d2eda02f96ebd51`

The complete solution build, prior runtime regressions,
closed-case approval guards, authorized stage replay,
worker recovery exhaustion and administrative JSON guards
passed. The 29-entry contract lock remains unchanged.
Historical preservation passed 10000/10000 and tenant
isolation passed 1000/1000.

See `M4_IMPLEMENTATION_PLAN.md` and
`M4_FINAL_COMPLIANCE_REVIEW.md`.

**Formal acceptance (2026-12-13):**

The user explicitly authorized merging and formally closing M4
after every consolidated acceptance gate passed.

- Implementation PR: https://github.com/dvdhtzr/EISC/pull/10
- Accepted candidate: 81342940c7d43fb86383de5efc333e289dffb8b4
- Implementation PR CI: https://github.com/dvdhtzr/EISC/actions/runs/49104106048
- Implementation merge: a96109221a27f82557c9f2fa576fef7e948d9bca
- Implementation main CI: https://github.com/dvdhtzr/EISC/actions/runs/49105342172
- Acceptance report SHA256: de2e57ab195b6c005e9f067ccb3a2fd2ce5a01ffaf4dbd59cc2c32d6ee4001be
- Locked M4 tool contract SHA256: 5dad4d875dbc6ef310f0cbe2f52938113881817fe10ec1750e7cddae23dfc877

Consolidated qualification:

- 39 unit tests passed.
- 244 ordinary integration tests passed.
- Local strict mutation: 659/745 actual kills (88.4564%).
- Independent CI mutation: 659/745 actual kills (88.4564%).
- Stryker.NET 4.16.0 and the strict 80% threshold are unchanged.
- T08: disabled drafting and auditable worker disposition,
  with zero model calls.
- E01: actual HTTPS event-to-task workflow.
- T04: actual HTTPS billing orchestration; 16 minutes,
  two SC units, 38.18 USD and zero speech visits.
- All prior acceptance and financial preservation gates passed.
- Live PostgreSQL and MinIO acceptance passed.
- Historical preservation: 10000/10000.
- Tenant isolation: 1000/1000.
- Linux socket-traced air-gap qualification passed.
- All six implementation PR and main CI jobs passed.

No acceptance criteria were waived.

M4 is formally accepted. M5 is authorized to begin only
after this documentation closeout is merged and all six
final main CI jobs pass.

The approved M6 corpus installation and model-facing tool
requirements, M7 audit export, M8 release qualification,
shared trusted application principal, bounded worker
recovery scope, verified evidence boundaries and retained
production release limitations remain in force.

AI remains disabled. No production claim transmission,
payment initiation or external runtime connectivity is
authorized.

**Scope:**
- `EI.Agents`: MAF agent classes per spec §5.1 (Intake, Evaluation, Staffing, Documentation, Billing, Revenue, Review, Transition, Audit).
- Tool contracts per spec §5.2 (`CallContext`, idempotency, audit emit).
- `DraftingAgent` present but returns `{"ai_disabled": true}` without touching Ollama.
- `EI.Worker` BackgroundService hosts orchestration runs.
- `EI.Api` minimal API endpoints from spec §7 (except AI routes).

**Acceptance criteria:**
- T08 passes.
- Every write endpoint requires `Idempotency-Key` and `If-Match`; replay returns the stored response.
- End-to-end: seed DEMO-001 → `POST /cases/DEMO-001/events` (E01) → task appears; T04 passes via API, not just fixtures.

## M5 — Complete deterministic operational workflows

**Implementation status (2026-12-13):** Local baseline
verification passed at the accepted M4 main commit.
The coordinated [M5 implementation plan](M5_IMPLEMENTATION_PLAN.md)
defines the product experience, secure browser foundation,
operational workflows and consolidated qualification.
M5 is accepted. Its deterministic workflows, browser walkthrough,
regression gates and Windows-native qualification are complete.
The original 28-page product brief was recovered and reviewed
in full, including the original screen designs and exceptions.
Its interactive walkthrough remains an acceptance dependency.

**Expanded M5 scope approved (2026-12-14):**

Complete the deterministic operational product described in
Cleveland Oakes's original product design before beginning M6.

The approved expansion includes referral and intake exceptions,
supervision and reassignment, staffing and ongoing monitoring,
manual PAPONE documentation, evaluation and screening,
IFSP amendments and recurring reviews, transition and closure,
and complete deterministic billing and reconciliation.

See [M5 deterministic completion plan](M5_DETERMINISTIC_COMPLETION_PLAN.md)
for work packages, evidence boundaries and acceptance criteria.

Existing milestone acceptance criteria remain mandatory.
The expansion does not authorize external system integrations,
real clinical approvals, actual financial execution, production
data processing or AI enablement.

The original AI-focused M6 is deferred. M6-D is the active deterministic
successor: policy packs, effective-date selection, explainable rule adapters
and jurisdiction-neutral orchestration. M7 and M8 remain future milestones.


**Branch:** `claude/m5-ui`

**Scope:**
- Five routes implement pp. 25–28 screens against the real API.
- Agency / case id / "SYNTHETIC" badge / "AI ON/OFF" indicator chrome.
- No internet-fetched fonts or analytics.
- Local session auth with Argon2id + TOTP; admin seed script.

**Acceptance criteria:**
- Manual demo of the pp. 25–28 walk-through runs against DEMO-001.
- Lighthouse offline run shows no third-party requests.
- Playwright smoke test records the four screens and fails on any outbound request.

## M6 — Optional AI drafting against local Ollama (deferred)

**Branch:** `claude/m6-drafting`

**Approved additional milestone allocation (2026-12-12):**
Implement and qualify the signed offline government-document
corpus installer required by specification section 10 before
model-backed drafting qualification.

The installer must verify signatures and content integrity,
reject untrusted or malformed bundles, preserve dated policy
versions, install only approved content, produce auditable
and replay-safe results, and operate without external
runtime connectivity.

M6 acceptance additionally requires successful signed
synthetic corpus installation, negative signature and
integrity probes, retained prior policy history, authorized
import enforcement, deterministic replay, and offline
indexing qualification.

Model-facing MAF function tools are required for the
authorized drafting path. They must not acquire independent
authority to write clinical or financial records.

## M6-D — Deterministic jurisdiction policy orchestration

M6-D replaces AI enablement as the active next step. It maps the Product
Design and Review Guide workflows to versioned jurisdiction policy packs and
existing deterministic calculators. Implemented adapters cover referral
deadlines, consent, eligibility evidence, authorization changes, transition
scheduling and billing claim intake. Each result carries rule, jurisdiction,
policy-version and source-bundle provenance. AI remains disabled.

Remaining work is scenario mapping and review-guide requalification. The
roadmap documentation should be revisited after that evidence pass to record
the final deterministic scorecard.

**Scope:**
- Ollama pulls pinned digests of `llama3.1:8b-instruct` and `nomic-embed-text` at install time (not runtime).
- `DraftingAgent` tool-call shape; locked schema from M0.
- `EI.Agents.Validation`: schema check + source-locator binding (spec §5.4).
- Draft-review UI (p. 28) with per-sentence accept / revise / reject.
- Prompt-and-schema version metadata on every draft.

**Acceptance criteria:**
- T11 passes end-to-end.
- Release-test set (p. 21) runs in CI; any cross-case disclosure or fabricated approval fails the build.
- A failed model call returns the user to the structured form.
- Audit entries store content hashes only; raw prompts and responses stay inside the Ollama container.

## M7 — Audit export, retention, parent inspection

**Branch:** `claude/m7-audit`

**Scope:**
- `EI.Export`: OMIG-style packet (indexed PDF + JSONL + hash manifest + recipient/purpose/release log) per p. 15.
- 6-year retention timer per record class.
- Legal-hold flag; parent-inspection export route.

**Acceptance criteria:**
- Packet built on machine A verifies byte-for-byte on machine B.
- Hash mismatch raises a release block.
- Retention timer sweep on a frozen clock produces the expected disposition proposals (dry-run only in v1).

## M8 — Packaging, backup and air-gap release

**Branch:** `claude/m8-release`

The approved M6 signed corpus installer and corpus bundle
must receive final offline release verification in M8.
Verify the signature, trusted key, content hashes, manifest,
installation reproducibility and offline operation.

**Scope:**
- `deploy/release.sh` producing a signed `.tar.gz` with images, model weights, current signed corpus bundle, migration tool, SHA-256SUMS.
- `deploy/install.sh`, `deploy/update.sh`, `deploy/rollback.sh`.
- `worker` nightly cron: gpg-encrypted `pg_dump` + `mc mirror` to configured NAS path; weekly restore-drill script.
- `/health` and `/status` with model digest, AI state, last backup, queue depth.

**Acceptance criteria:**
- On a fresh VM with no network, install from the bundle → stack healthy → T01–T11 pass → backup/restore drill passes → `/status` reports `air_gap: true`.
- No log line contains an outbound hostname.

### M8 final scorecard

M8 is qualified for the native Windows, deterministic, synthetic release scope.

- Offline packaging: `New-EiscRelease.ps1` emits a ZIP, `manifest.json`, and SHA-256 file list; install/update verify every listed file and the ZIP has a sidecar checksum.
- Lifecycle: install, update, and rollback are repeatable PowerShell workflows. PostgreSQL and blob backup/restore use the supplied native `pg_dump`/`pg_restore` and filesystem scripts.
- Runtime: `/health` and `/status` report M8, `air_gap: true`, and `ai_enabled: false`.
- Air-gap: the deployment path is Windows-only with no Docker, WSL, Bash, Linux namespace, or model runtime dependency.
- Acceptance: deterministic unit/integration suites and the native Windows qualification runner are release gates; DEMO-001 remains synthetic and disposable.

The release does not claim to install PostgreSQL or distribute trusted certificates; those remain operator-provisioned Windows prerequisites.

## Post-M8 product roadmap

The next product-completion phase is defined in [POST_M8_PRODUCT_ROADMAP.md](POST_M8_PRODUCT_ROADMAP.md), with a reusable continuation prompt in [POST_M8_HANDOFF_PROMPT.md](POST_M8_HANDOFF_PROMPT.md). It covers M9-M16: persisted workspace completion, administration, disposable database lifecycle, real operational workflows, production-mode separation, and interactive acceptance.

---

## Cross-milestone definition of done

Every PR must satisfy:

1. CI green on `build-dotnet`, `unit`, `integration`, `air-gap`, `build-web`, `compose-config`.
2. No new project reference introduces a path from `EI.Domain` or `EI.Rules` to `EI.Agents`.
3. Every new endpoint has an `audit_event` emit and an idempotency test.
4. Every new model-calling path records `prompt_version`, `model_digest`, `schema_version`.
5. `docs/roadmap.md` status table updated; PR description links the brief page(s) it implements.

### R3.1 package qualification checkpoint

R3.1 qualified on 2026-12-14.

Accepted application and harness tree:
4e9838d347c4d985245d2dcefa04cd33d86eaa52

See `docs/M5_R3_1_PACKAGE_ACCEPTANCE.md`.

Both independent live acceptance phases passed.
17 authenticated browser journeys and 183 assertions passed.
All retained final M5 gates remain mandatory.

R3.2 package accepted 2026-12-15. See `docs/M5_R3_2_PACKAGE_ACCEPTANCE.md`.
Proceed with R3.3 manual PAPONE documentation.
M5 remains open. AI remains OFF.

## R3.3 package qualification checkpoint

R3.3 qualified on 2026-12-15.

Qualified application and acceptance tree:
80b47f3e04df6e141ff68cda6f01b4e6d28bf533

See docs/M5_R3_3_PACKAGE_ACCEPTANCE.md.

18 authenticated browser journeys and 232 assertions
passed with all previous assertions retained.
Independent signing and staffing review passed.
Audit integrity verified; zero outbound browser requests.

Next implementation package:
M5-R3.4 - Intake, supervision and coverage.

Cross-package financial-release and final compliance
requirements remain mandatory. No production signing
system is approved. AI remains OFF. M5 remains open.

## M5 formal closeout candidate

As of the retained reconciliation dated 2026-12-18, M0-M4 and M5 R3.1
through R3.7 are recorded as complete. The terminal R3.7 evidence is:

`C:\Users\dvdht\AppData\Local\EISC-M5Acceptance\M5-R37-Live-R8-20261218-172906`

The required persisted R3.1-R3.7 acceptance markers and
`M2_LIVE_ACCEPTANCE_PASS` were found. Historical FAIL and STOP records remain
preserved as superseded attempts and are not deleted or overwritten.

M5 R3.8, R4, R5, M6, and later roadmap items remain intentionally unstarted.
AI remains OFF. No production authority is authorized.

**M5 formal status: PENDING EXPLICIT USER AUTHORIZATION — NOT FORMALLY CLOSED.**

Do not merge, push, trigger hosted CI, deploy, or represent M5 as formally
closed until the user explicitly authorizes that final action.

## M5 formal closure authorization recorded

Formal M5 closure was explicitly authorized by the user on
2026-12-18T20:09:48.0335126-05:00.

M5 is formally closed for the authorized scope:

- M0-M4.
- M5 R3.1 through R3.7.
- Retained M5 acceptance and regression evidence.
- The reconciled terminal R3.7 evidence:
  C:\Users\dvdht\AppData\Local\EISC-M5Acceptance\M5-R37-Live-R8-20261218-172906

M5 R3.8, R4, R5, M6, and later roadmap items remain intentionally unstarted.

This closure does not authorize production execution, deployment, external
submission, hosted CI, or any automatic clinical, eligibility, placement,
transfer, billing, signature, or service effect. AI remains OFF. Tenant
isolation, RLS, append-only history, privilege boundaries, and all human-review
requirements remain in force.

No source files or retained evidence were changed by this closure action.

## M5-R3.8 implementation candidate

The first deterministic revenue-operations vertical slice is recorded in
docs/M5_R3_8_REVENUE_OPERATIONS.md. It adds explicit activity and unit
basis boundaries, evidence-gated claim states, remittance reconciliation,
immutable reversal/correction handling and uncertain manual-transfer
reconciliation. The candidate was locally qualified on 2026-12-20; final M5
closeout remains pending R4/R5 evidence.

## M5-R3.8 local qualification reconciliation

Local qualification completed on 2026-12-20. The focused R3.8 suite passed
54/54 tests. The full isolated acceptance harness passed the retained M2
live acceptance, ordinary M5 regression phase, split acceptance phase,
live PostgreSQL/MinIO checks, authenticated browser/API workflows, billing,
recovery, staffing, evaluation, emergency-access and AI-OFF checks.

R3.8 is locally qualified for the synthetic, deterministic scope. M5 R4
interactive demonstration and M5 R5 final consolidated qualification remain
open until their evidence is separately recorded. AI remains OFF.

## W1 — Windows-only platform migration

The platform target is now Windows-only everywhere. This is a roadmap change
approved after the local M5 qualification and before implementation. Linux
containers, Linux shell harnesses, Linux network namespaces, Linux-specific CI
jobs and Linux-only documentation must be replaced before final release.

See [WINDOWS_ONLY_PLATFORM_MIGRATION.md](WINDOWS_ONLY_PLATFORM_MIGRATION.md)
for scope, sequencing and exit criteria. Existing Linux-backed qualification
remains historical until Windows-native replacement gates pass.

## WN — Native Windows deployment rewrite

Because the target machine is Windows 10 Home, Docker Windows containers are
not available and Docker Linux containers violate the Windows-only requirement.
The implementation path is therefore a native Windows rewrite. See
[WINDOWS_NATIVE_REWRITE_PLAN.md](WINDOWS_NATIVE_REWRITE_PLAN.md).
