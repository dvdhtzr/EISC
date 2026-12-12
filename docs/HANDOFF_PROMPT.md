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

Last merged milestone: M0 (PR #1); acceptance not complete.
Open branch: fix/m0-baseline
Open PR: https://github.com/dvdhtzr/EISC/pull/2 (draft; CI acceptance pending).
Failing acceptance tests: T01-T11 remain skipped, by design in M0.
Open TODOs: Verify all six CI jobs on the corrective PR; do not begin M1 until M0 is accepted.

===========================================================
Next task  <-- update this block at the end of every PR -->
===========================================================

Current task: M0 corrective baseline; review and validate fix/m0-baseline.
Only after M0 acceptance and merge, begin the following milestone:

Milestone: M1 — Domain model and rule engine (deadlines, consent).
Branch to create from main: `claude/m1-rules`.
Scope and exit criteria: see `docs/roadmap.md` § M1.
Tests to unblock: T01, T03, T05, T07, T10.
Interview the user only for genuinely unresolved choices. Default: start
with the entity model for `agency`, `person`, `case`, `event`, `task`, and
the deadline module; add the consent and transition modules once T01, T03,
T07 and T10 pass.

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
