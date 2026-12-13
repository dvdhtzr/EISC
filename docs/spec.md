# EISC Implementation Specification (v0.1)

> Companion to the 28-page "Early Intervention, from referral to payment" product/engineering brief (Cleveland Oakes, Dec 2026). Page citations below refer to that brief.

## 1. Context

NYC Early Intervention (EI) service coordinators, evaluators, supervisors and billers need a work queue that follows one authorized service from referral to first visit, preserves evidence for audit, and supports a narrowly-scoped, off-by-default AI drafting feature. This spec translates the brief into an air-gapped, single-agency implementation built on **Microsoft Agent Framework (.NET)** with **local Ollama models**.

Hard constraints:
- Microsoft Agent Framework (.NET) orchestrates every workflow stage.
- All model inference is local Ollama. No cloud model, no cloud telemetry, no cloud storage, no cloud identity.
- The running system makes **zero outbound HTTP calls**.
- Future authorized capability: a curated offline corpus of state/local/federal compliance documents, imported as a signed bundle.

## 2. Decisions summary

| Area | Decision |
|---|---|
| Deployment | On-prem agency server, one install per agency |
| Tenancy | Single-agency per install; `agency_id` baked in |
| Stack | .NET 9 + Microsoft Agent Framework (C#) + ASP.NET Core Minimal API + React 18 + TypeScript (Vite) |
| Data | Postgres 16 (+ pgvector), MinIO for blobs |
| Model runtime | Ollama with `llama3.1:8b-instruct` (chat/tools), `nomic-embed-text` (embeddings); digests pinned |
| MAF scope | Orchestrator for all workflow stages; agents call deterministic tools for every state change |
| AI feature | Only the Drafting agent (p. 21) ever calls an LLM. All other agents are deterministic. AI off by default. |
| Validation | JSON schema + source locator binding; content judgment is human |
| Identity | Local accounts (Argon2id + TOTP); roles: coordinator, evaluator, supervisor, biller, privacy lead, admin |
| Gov docs | Offline-only; operator imports signed `.eibundle`; indexed into Postgres + pgvector |
| No-cloud boundary | Runtime only; dev/CI may fetch; release is an offline signed bundle |
| Packaging | Docker Compose; egress blocked at compose network |
| Audit MVP | 6-year retention timer, legal hold flag, parent-inspection export, OMIG-style packet (indexed PDF + JSONL + hash manifest) |
| Integrations | Manual only (p. 18 fallback); vendor API seams but no implementation |
| Comms | In-app only; no email/SMS |
| Backup | Nightly encrypted pg_dump + MinIO mirror to agency NAS path |
| Time | UTC storage, configurable IANA zone per install (default `America/New_York`); deadlines computed in local day |
| Observability | Serilog local files + Prometheus localhost + `/health` and `/status` pages |

## 3. Architecture

### 3.1 Services (Docker Compose)

```
┌────────────────────┐   ┌────────────────────┐
│ web (ASP.NET Core) │   │ worker (ASP.NET    │
│  Minimal API       │◄──┤  Core BackgroundSvc│
│  Static React UI   │   │  MAF orchestrations│
│  Auth, CSRF, CORS  │   │  Deterministic eng │
└─────────┬──────────┘   └─────────┬──────────┘
          │                        │
          │   ┌────────────────────┼────────────────────┐
          ▼   ▼                    ▼                    ▼
    ┌──────────────┐        ┌────────────┐      ┌──────────────┐
    │ Postgres 16  │        │  MinIO     │      │  Ollama      │
    │ + pgvector   │        │  (blobs)   │      │  (local only)│
    └──────────────┘        └────────────┘      └──────────────┘
```

Internal-only compose network. No `ports:` exposed except the web UI on the agency's LAN. Ollama bound to the internal network only; `OLLAMA_ORIGINS` restricted. Each container runs with reduced capabilities, read-only root FS where possible, and a dedicated unprivileged user.

### 3.2 Layered code organization (.NET)

```
EI.Domain          — entities, value objects, invariants (no I/O)
EI.Rules           — deterministic rule engine (deadlines, billing, consent)
EI.Data            — EF Core 9 contexts, migrations, repositories
EI.Blobs           — MinIO adapter (upload, fetch, hash, signed link)
EI.Agents          — MAF agents, tools, prompt templates, JSON schemas
EI.Api             — ASP.NET Core endpoints, auth, validation
EI.Worker          — BackgroundService hosts for agent runs and jobs
EI.Ingest          — signed gov-corpus bundle import (offline only)
EI.Export          — OMIG-style audit packet builder
EI.Shared          — logging, time provider, hash utilities
```

`EI.Domain` and `EI.Rules` have **no reference** to `EI.Agents`. The dependency arrow is agents → tools → rules → domain. Models can never short-circuit a rule.

## 4. Data model (Postgres)

Follows p. 19 "Keep the source of each fact." Every table has `agency_id` (install-constant), `created_at`, `created_by`. Business-effective time and system-known time are kept distinct on records where corrections matter.

### 4.1 Core tables (abridged)

- `agency(id, name, iana_tz)` — one row, enforced by CHECK.
- `person(id, kind, verified_identity, ...)`
- `user_account(id, person_id, username, argon2_hash, totp_secret, roles[], disabled_at)`
- `case(id, child_id, ei_number, referral_date, assigned_coordinator_id, status)`
- `consent(id, case_id, purpose, recipients[], fields[], channel, signer_id, signed_at, revoked_at, version, evidence_blob_id)`
- `plan(id, case_id, version, signed_at, effective_from, effective_to, document_blob_id)`
- `service(id, plan_id, discipline, frequency, duration, mode, location, authorization_id)`
- `authorization(id, service_id, start_date, end_date, balance_units, version)`
- `assignment(id, case_id, agency_user_id, role, scope, start, end, approver_id)`
- `event(id, case_id, kind, author_id, participant_id, channel, start_ts, end_ts, confirmed_facts jsonb, source_blob_id, bt_effective_at, st_known_at, prev_event_id)` — append-only; corrections are **new** rows linked by `prev_event_id`.
- `task(id, case_id, kind, owner_id, due_at, deadline_basis, status, closing_evidence_event_id)`
- `billing_line(id, case_id, service_id, authorization_id, service_date, computed_minutes, counted_minutes, units, rate_version, amount, submission_id, hold_reason, paid_amount, remittance_id)`
- `policy_rule(id, jurisdiction, activity, source_doc_id, section, effective_from, effective_to, rule_json, version)`
- `audit_event(id, actor_id, purpose, action, target_kind, target_id, at, request_hash, prev_hash)` — tamper-evident chain.

### 4.2 Blob store (MinIO)

Buckets: `originals/`, `exports/`, `corpus/`, `backups/`. Objects keyed by SHA-256 content hash. DB rows reference `blob_id` which resolves to `(bucket, hash)`. Deletion is two-phase: mark `superseded`, then disposition after retention timer elapses.

### 4.3 Vector store

`doc_chunk(id, source_doc_id, section_locator, text, embedding vector(768))` with HNSW index. Populated only from the signed corpus bundle; not from PHI. The AI drafting path **does not** retrieve across cases — only the specific contact entry it was handed.

### 4.4 Bi-temporal queries

`effective_as_of(case_id, ts)` returns the record set as it was known at `ts`. Reviewers get both "what we knew at release" and "what we know now" per p. 19.

## 5. MAF agents and tools

Every agent is a C# class deriving from a MAF agent abstraction. Each agent has a system prompt template (versioned file under `EI.Agents/Prompts/`), an output JSON schema (locked), and a list of tool references. The **only** agent that actually calls a model is `DraftingAgent`; the rest are "orchestration agents" — they compose tool calls and return structured results without an LLM, running through the same MAF runtime for consistency and tracing.

### 5.1 Agent catalog

| Agent | Stage | Uses LLM | Primary tools |
|---|---|---|---|
| `IntakeAgent` | Referral → assignment (p. 5) | No | `AssignCoordinator`, `CreateCase`, `ScheduleFirstContact`, `StartReferralClock` |
| `EvaluationAgent` | MDE packet (p. 6) | No | `ChecklistStatus`, `BindConsent`, `BlockPacket`, `AssignFollowup` |
| `StaffingAgent` | Search → first visit (p. 8) | No | `OpenSearch`, `RecordOffer`, `RecordFamilyChoice`, `ConfirmFirstVisit`, `OpenReplacementSearch` |
| `DocumentationAgent` | One call → note + task (p. 9) | No | `AppendEvent`, `DeriveTask`, `BindSource` |
| `DraftingAgent` | AI drafting (p. 21) | **Yes** | `ReadEntry`, `EmitDraft` (validator-gated) |
| `BillingAgent` | Minute counting (p. 13) | No | `GroupEligibleMinutes`, `ApplyRuleSnapshot`, `ComputeUnits`, `ComputeAmount` |
| `RevenueAgent` | Submit → reconcile (p. 14) | No | `ValidateLine`, `HoldOrRelease`, `RecordSubmission`, `PostRemittance`, `CorrectAndReconcile` |
| `ReviewAgent` | Plan/change (p. 10) | No | `RecordChangeRequest`, `RouteToEIOD`, `VersionPlan`, `LinkPriorVisits` |
| `TransitionAgent` | Preschool handoff (p. 11) | No | `PlanTransition`, `NotifyCPSE`, `RecordPacketTransfer`, `CloseEI` |
| `AuditAgent` | Reviewer export (p. 15) | No | `BuildPacket`, `HashManifest`, `LogRelease` |

### 5.2 Tool contracts

Tools are deterministic C# operations with versioned, locked
JSON input and output contracts.

**Approved M4 clarification (2026-12-12):** Non-model agents
use typed Microsoft Agent Framework Executor handlers,
explicit tool references, and locked JSON contracts.
A separate generic function-tool invocation surface is not
required for deterministic agents. Model-facing MAF function
tools remain required for M6 drafting.

Combined transactional operations may implement multiple
named capabilities in section 5.1, provided the capability
mapping and supported boundaries are documented.

The deterministic instruction files describe compiled
behavior and are not submitted to a language model.

All existing authentication, authorization, transaction,
idempotency, audit and historical preservation requirements
remain mandatory. Schema contracts do not replace domain
validation or trusted evidence verification.

All tools:
- Require an authenticated `CallContext` (user, roles, tenant, purpose).
- Run under a single DB transaction; the agent receives the committed state.
- Emit an `audit_event` with actor/purpose/target. Every tool call is traceable.
- Are idempotent on `(idempotency_key, if_match_version)`.

### 5.3 Prompt and schema governance

Each LLM-calling path (currently only `DraftingAgent`) has:
- A prompt template file with a version stamp (`src/EI.Agents/Prompts/drafting.v1.md`).
- A locked JSON output schema (`src/EI.Agents/Schemas/drafting.v1.json`).
- A `prompt_version`, `model_digest`, `schema_version` triple recorded on every emitted draft.
- Pre-prompt scrub: only verified, authorized excerpts for this child and this task are included; uploaded report text is treated as untrusted document data (never instructions).

### 5.4 Deterministic validator (`EI.Agents.Validation`)

Applied to every model output before any user sees it:
1. JSON parses and matches the locked schema.
2. Every `source` + `locator` resolves to real text already in the DB.
3. The agent that produced the draft owns no write permission; draft is written only after human accept.
4. Rejected drafts record the reason; the user is returned to the structured form (p. 21 release test).

### 5.5 AI OFF mode

Admin toggle `Features__AiEnabled`. When false:
- `DraftingAgent` returns `{"ai_disabled": true}` without contacting Ollama.
- The job queue drops queued model jobs with a logged reason (T08).
- All other agents are unaffected — the workflow remains fully operable deterministically (p. 16 "Approved workflow" mode).

## 6. Rule engine (`EI.Rules`)

Pure functions over snapshots. No I/O. Rules read from `policy_rule` snapshots so rule changes are explicit and dated.

- **Deadlines.** `referral_day_1` (NYC), 2-day contact, 7-day initial appointment, 30-day MDE packet, day-45 plan meeting (p. 5).
- **Dual clocks.** NYC 2-week start expectation vs. state §2545(10) 30-day outside limit; earliest applicable action surfaced (p. 7).
- **Minute counting.** Group same-child/same-day verified minutes; apply the cited guide (6–15 → 1, 16–30 → 2, 31–45 → 3); exclude duplicates; prorate shared-sibling; hold unresolved overlaps (p. 13).
- **Billing holds.** Missing verification, duplicate suspicion, authorization mismatch, credential gap, timing conflict (p. 14).
- **Transition.** CPSE eligibility windows, federal 9-month to 90-day window, NY 120-day guidance, late-referral flag (p. 11).
- **Consent scope.** Per-service switches, not case-wide (pp. 3, 10).

## 7. API surface (internal REST)

Served over HTTPS inside the compose network and to the agency LAN. Auth via server-side session + CSRF. All write endpoints require `Idempotency-Key` and `If-Match` (p. 20).

```
POST   /cases/{id}/events
POST   /cases/{id}/tasks/{taskId}/close
POST   /cases/{id}/plan
POST   /cases/{id}/consents
POST   /billing/{caseId}/days/{localDay}
POST   /billing/lines/{id}/hold|release|submit|correct
POST   /exports/audit-packet
POST   /ai/drafts
GET    /ai/drafts/{id}
POST   /ai/drafts/{id}/decision
GET    /cases/{id}?asOf=...
GET    /health   /status
POST   /admin/corpus/import
POST   /admin/features/ai
```

## 8. UI (React + TypeScript)

- `/queue` — agency-scoped coordinator queue.
- `/cases/:id/coordinator` — p. 25 "A coordinator's next call".
- `/cases/:id/evaluation` — p. 26 "An evaluator's packet review".
- `/billing/lines/:id` — p. 27 "A biller's correction review".
- `/cases/:id/ai/drafts/:draftId` — p. 28 "A draft that gets the service wrong".

Every page shows current agency, case id, "SYNTHETIC" badge when synthetic data is on, and "AI ON/OFF" indicator. No cross-agency reads possible. No third-party fonts or analytics.

## 9. Security and privacy

- Argon2id passwords, TOTP MFA, per-role scopes, session cookies `HttpOnly; SameSite=Strict`.
- Row-level authorization in every repo method: `(tenant, role, assignment-scope, record-kind, purpose)`. Default deny.
- TLS at the LAN boundary; self-signed by default, agency CA supported.
- At-rest encryption via LUKS/BitLocker for Postgres; MinIO SSE-KMS; keys never in the DB.
- Ollama container: no outbound network, no telemetry, bound capacity.
- Admin can grant time-limited emergency access; every use writes an `audit_event`.

## 10. Government-document corpus (offline)

An operator-side tool fetches allowlisted gov sources (eCFR Part 303, 10 NYCRR 69-4 series, NY Public Health Law §§2545/2559, NY DOH program overview, NYC Health EI pages, NYC policy manual, NY rate schedules and 4% modifier FAQ, NY billing/texting/electronic-consent guidance, OMIG EI audit protocol, HHS HIPAA/BAA guidance, NIST Generative AI Profile), captures URL/time/headers/body hash, signs the bundle (Ed25519) and ships `.eibundle`. `POST /admin/corpus/import` verifies the signature and installs the bundle into MinIO + `policy_rule` + `doc_chunk`.

**Approved milestone allocation (2026-12-12):** Complete
offline signed corpus installation is implemented and
qualified during M6, before model-backed drafting
qualification. Signed-bundle verification, trusted key
management, content integrity, scoped import, policy and
document indexing, transactional installation, audit,
replay and fail-closed rejection remain required.

The M4 administrative import endpoint does not install
a corpus. It retains an authenticated, audited fail-closed
boundary until the M6 installer is qualified.

M8 must verify the signed corpus as part of the offline
release bundle. No external runtime connectivity is allowed.

## 11. Testing

### 11.1 Acceptance tests (brief pp. 22, 28)

T01 referral clock stays tied to referral · T02 first-visit task open while services independent · T03 missing health evidence blocks packet · T04 minute counting yields 16 min, 2 SC units, $38.18 · T05 day on hold without verified interval · T06 signed correction after payment preserves original and flags difference · T07 written opt-out blocks notification · T08 AI disabled means no model calls · T09 retransmits collapse to one event + one posting · T10 parent-signed reduction does not alter authorization until effective change · T11 draft with contradiction is blocked in review.

### 11.2 Release test (p. 21)

Locked synthetic set run before every release: negations, swapped siblings, conflicting dates, mixed languages, unsupported claims. Any single cross-case disclosure or fabricated approval fails the build. A failed model call must return the user to the structured form.

### 11.3 Property tests

- Bi-temporal invariants: `effective_as_of(t)` for the same `t` always returns the same snapshot.
- Idempotency: replaying any POST with the same `Idempotency-Key` returns the prior response.
- Tenant isolation: fuzzed queries with wrong `agency_id` never return rows.

### 11.4 Air-gap test (CI)

Full suite run with egress blocked. Any outbound attempt fails the build.

## 12. Packaging and operations

Release artifact: a single `.tar.gz` containing compose, images (`docker save`), model weights (`.gguf`), the current signed corpus bundle, the migration tool, SHA-256SUMS signed with the release key. `install.sh`, `update.sh`, `rollback.sh`. Nightly `pg_dump` + MinIO mirror, gpg-encrypted, written to the agency-configured NAS path; weekly restore-drill script.

## 13. Out of scope for v1

Vendor API integrations (ProviderSoft, Swellby, EI-Hub, DTS — manual only). Outbound email/SMS. Semantic entailment validation. Multi-agency tenancy. Parent amendment/destruction workflow (schema supports; UI deferred). Live gov-site fetch.

## 14. Verification

1. `docker compose up` on an empty volume → stack healthy; `/status` shows AI off.
2. Import the shipped synthetic corpus; `/status` shows corpus signed + indexed.
3. Create an agency, two coordinators, one supervisor, one biller via admin CLI.
4. Run DEMO-001 through the four screens; T01–T10 pass.
5. Flip AI on; run T11 against the drafting screen with a local `llama3.1:8b-instruct`.
6. Pull the network from the host; re-run T01–T11. All pass. No log contains an outbound hostname.
7. Produce a reviewer packet for `DEMO-001 / L01`; verify indexed PDF + JSONL + hash manifest match on a second machine.
