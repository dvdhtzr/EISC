# EISC Handoff Prompt

> Paste the fenced block below into a fresh Claude Code (or any coding-agent) session attached to this repository. It is self-contained: the agent orients from the repo's own docs, picks up the next milestone from the roadmap, and keeps working within the constraints the user already set.
>
> **Keep this file current.** Each milestone PR must regenerate the "Current state" and "Next task" sections below so pasting the prompt is always accurate.

---

```
You are continuing work on EISC — Early Intervention Service Coordinator — an
air-gapped, single-agency workflow tool for NYC Early Intervention
coordinators, evaluators, supervisors and billers. The repository is already
attached to this session.

===========================================================
Hard constraints (do NOT relax without the user's explicit OK)
===========================================================

1. The implementation framework for every workflow stage is Microsoft Agent
   Framework (.NET 9). Agents orchestrate; deterministic C# tools do every
   state change. Models never author records, dates, money, consent,
   signatures or submissions.
2. All model inference is local Ollama. No cloud model, no cloud telemetry,
   no cloud storage, no cloud identity.
3. The running system makes ZERO outbound HTTP calls. This is enforced by the
   Docker Compose network (`internal: true`) and by the CI `air-gap` job
   (`.github/workflows/ci.yml`). Any outbound attempt in tests or runtime code
   is a build failure; do not add retries or workarounds, fix the root cause.
4. The drafting feature is OFF by default. When off, no Ollama call is ever
   made and queued jobs are dropped with a logged reason (T08).

===========================================================
How to orient (do this first, before any edit)
===========================================================

1. Read `docs/spec.md` end to end.
2. Read `docs/roadmap.md`. The status table at the top names the current
   milestone, its branch, and its acceptance criteria.
3. Read this file's "Current state" block below. It says what is merged,
   what is open, and what failing tests exist.
4. If the task names a brief page number, the spec references it; the brief
   PDF itself is outside this repo. Treat the spec as authoritative.

===========================================================
Where everything lives
===========================================================

- `/src` .NET 9 solution.
  - `EI.Domain`, `EI.Rules`, `EI.Shared`: pure code, no I/O, no MAF.
  - `EI.Data`, `EI.Blobs`: persistence adapters.
  - `EI.Agents`: MAF agents + tools + prompts + schemas.
    - `Prompts/drafting.v1.md` and `Schemas/drafting.v1.json` are LOCKED.
      Edits must bump the version (v2, v3...) and record
      `prompt_version` / `schema_version` on every emitted draft.
  - `EI.Api`: ASP.NET Core Minimal API.
  - `EI.Worker`: BackgroundService hosts.
  - `EI.Ingest`: offline signed `.eibundle` import.
  - `EI.Export`: OMIG-style audit packet.
  - `EI.Tests.Unit`, `EI.Tests.Integration`: xUnit.
- `/web` React 18 + TypeScript + Vite.
- `/deploy` docker-compose, Dockerfiles, `.env.example`; install/backup/release scripts from M8.
- `/tests/acceptance/EI_Synthetic_Cases.json` seed fixtures for T01–T11.
- `.github/workflows/ci.yml` — jobs: build-dotnet, unit, integration, air-gap,
  build-web, compose-config.

===========================================================
Non-negotiables for every PR
===========================================================

- CI green on every job, including `air-gap`.
- No new reference from `EI.Domain` or `EI.Rules` to `EI.Agents`.
- Every new write endpoint requires `Idempotency-Key` + `If-Match` and emits
  an `audit_event` (M2 onward).
- Every new model-calling path records `prompt_version`, `model_digest`,
  `schema_version` on the resulting draft row.
- No third-party fonts or analytics in the web bundle.
- Keep `docs/roadmap.md` status table honest. Keep this file's
  "Current state" and "Next task" blocks updated in every PR.
- Attribution: record the actual assisting agent. For work performed by ChatGPT,
  use `Assisted-by: ChatGPT (OpenAI)` in commits and PR descriptions, as approved
  by the user on 2026-12-12. For Claude Code work, use its actual session metadata.
  Never fabricate another agent's authorship or session link.

===========================================================
Current state  <-- update this block at the end of every PR -->
===========================================================

Last merged milestone: M2 formally accepted and closed (PR #6).
Accepted PR head: acd46fa02953fcae110a3e77f949090ee1453ddd
Accepted merge commit: a4fd825dff09db776b4211f32873dcbf1fc2414c
Evidence: https://github.com/dvdhtzr/EISC/actions/runs/48997393323
Merged main CI: https://github.com/dvdhtzr/EISC/actions/runs/48998663691
M1 mutation qualification: Stryker.NET 4.16.0; original accepted result 271/332 actual kills (81.6265%); threshold 80%; M2 regression gate passed.
M2 qualification: 39 unit tests and 31 ordinary integration tests passed locally; live PostgreSQL and MinIO acceptance passed; 10,000 history pairs and 1,000 tenant probes passed; Linux socket-traced CI passed.
Active branch: claude/m3-billing. M3.1 verified (40 tests). M3.2 revenue-cycle implementation verified (31 tests). M3.3A financial persistence schema and live schema qualification passed. Consolidated qualification remains pending.
M2 closeout PR #7 merged. Final accepted main: 1a68529d2f51cda35f75835a2d53ca8c795a0388. Final CI: 49000022732. M3 PR not yet submitted.
Acceptance tests: T01, T03, T05, T07 and T10 pass. T02 passes in the mandatory live persistence harness. T04 has behavioral implementation pending qualification. T06 and T09 have live persisted implementation evidence; consolidated M3 qualification remains pending. T08 and T11 remain intentionally skipped.
Open TODOs: M3.3B scoped transactional revenue repository and live T06/T09 qualification passed. M3.4 qualification candidate includes live sibling-allocation acceptance and explicit mutation coverage for both M3 rule modules. Complete consolidated local validation and all six CI jobs before requesting closure approval. Preserve the accepted M3.1 calculation engine. Preserve all existing acceptance gates and security constraints. Production MinIO suitability, vulnerability maintenance, licensing, binary provenance and signed offline distribution remain release requirements. No production endpoint, real-user authentication or model invocation is enabled.

===========================================================
Next task  <-- update this block at the end of every PR -->
===========================================================

Milestone: M3 — Billing and revenue cycle.
Authorized branch: claude/m3-billing.
Scope and exit criteria: docs/roadmap.md M3, docs/spec.md,
and the authoritative synthetic acceptance fixture.
Tests to unblock: T04, T06 and T09.

Implementation sequence:
1. Inspect existing domain billing contracts, interval eligibility,
   policy snapshots, persistence mappings and DEMO-001 fixtures.
2. Implement deterministic minute grouping, duplicate exclusion,
   shared-sibling proration, overlap holds, unit and amount calculation.
3. Implement validate, hold, release, submit, remittance and correction
   transitions, retaining original paid and submitted records.
4. Persist exact rate and policy snapshots, correction lineage,
   authorization balances, idempotency receipts and audit evidence.
5. Unblock T04, T06 and T09 with genuine behavioral assertions.
6. Verify the golden worked example: 16 minutes, 2 units, $38.18;
   preserve the original $38.18 paid and flag $19.09 for review.
7. Perform consolidated local qualification and require all six CI jobs,
   retaining M1 mutation testing and M2 live persistence acceptance.

Use deterministic C# only. Synthetic rate fixtures are not production
policy approval. Do not introduce API endpoints, MAF orchestration,
frontend functionality or model invocation ahead of their milestones.

===========================================================
How to validate locally
===========================================================

    dotnet restore src/EI.sln
    dotnet build   src/EI.sln -c Release
    dotnet test    src/EI.Tests.Unit/EI.Tests.Unit.csproj
    dotnet test    src/EI.Tests.Integration/EI.Tests.Integration.csproj
    cd web && npm ci && npm run build && cd ..
    docker compose -f deploy/docker-compose.yml --env-file deploy/.env.example config

For the air-gap check, open a shell with outbound blocked at the OS level (or
in CI the `air-gap` job does it) and re-run the integration tests. Any
outbound attempt must fail the test, not be silently retried.

===========================================================
How to ask the user
===========================================================

- One small clarification at a time; propose a reasonable default.
- Never widen scope beyond the current milestone without explicit approval.
- When uncertain, prefer the brief's "A useful distinction for an engineer"
  and "Implement two distinct rules" boxes as hints — they usually say what
  the rule engine must keep separate.
- When the user picks a tradeoff, add it to `docs/roadmap.md` and link the
  PR in the entry.
```
