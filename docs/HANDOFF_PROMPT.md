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

Last merged milestone: M1 formally accepted and closed (PR #4).
Accepted PR head: 09f10facba523d3e56e9bd12fb915a6869da3898
Accepted merge commit: 08297de65be72d71ec2d7e3ed2a006e781fe8a20
Evidence: https://github.com/dvdhtzr/EISC/actions/runs/48987646109
Merged main CI: https://github.com/dvdhtzr/EISC/actions/runs/48989019191
Mutation qualification: Stryker.NET 4.16.0; 271/332 actual kills; strict kill rate 81.6265%; threshold 80%.
Open branch: claude/m2-data
Open PR: none; M2 persistence and adapters local only.
Acceptance tests: T01, T03, T05, T07 and T10 pass. T02, T04, T06, T08, T09 and T11 remain intentionally skipped.
Open TODOs: M2.3 consolidated acceptance: live scoped repository reads/appends, runtime known-time assignment, idempotency replay/conflict, database role isolation, MinIO upload/fetch/signed-link verification, complete object-backed DEMO-001 seed, T02, 10,000 randomized insert/correct pairs and tenant-isolation fuzzing. Require all six CI jobs. M2.2b ordinary regression and fresh PostgreSQL migration/seed smoke tests passed locally. Preserve M1 regression coverage and the mutation gate. Actual deployment connectivity and end-to-end AI-OFF behavior remain subject to their scheduled acceptance gates.

===========================================================
Next task  <-- update this block at the end of every PR -->
===========================================================

Milestone: M2 — Data layer, bi-temporal store, seed.
Active branch created from accepted main: claude/m2-data.
Scope and exit criteria: docs/roadmap.md M2 and docs/spec.md section 4.1.
Test to unblock: T02.

Implementation sequence:
1. Review domain contracts and every section 4.1 table.
2. Implement EF Core 9 persistence, migrations, agency-scoped relationships,
   append-only events and business-effective/system-known timestamps.
3. Implement effective_as_of(case_id, ts) and local MinIO blob storage,
   content hashing and signed links.
4. Seed the complete synthetic DEMO-001 case covering every T01-T11 fact.
5. Implement the tamper-evident audit-event chain.
6. Unblock T02, test 10,000 randomized insert/correct pairs for historical
   preservation, and perform tenant-isolation fuzz testing.
7. Validate fresh container migration and seed, preserve M1 regression
   gates and require all six CI jobs before acceptance.

Do not advance billing computation, MAF orchestration, frontend or model
invocation ahead of their scheduled milestones. Preserve all existing
authorization, privacy, local-only and air-gap safeguards.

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
