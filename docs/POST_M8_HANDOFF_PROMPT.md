# Handoff Prompt: EISC Post-M8 Product Completion

Continue work in:

`C:\Users\dvdht\source\repos\EISC`

The repository is on `main`. M0-M8 are complete and pushed. The current post-M8 planning documentation is `docs/POST_M8_PRODUCT_ROADMAP.md`.

## Current state

- M0-M8: complete and qualified for the deterministic native Windows scope.
- Latest release closure: M8 was pushed before this post-M8 work.
- AI: intentionally disabled; do not enable it.
- Platform: Windows-only.
- No Docker, WSL, Bash, Linux namespaces, Linux socket tracing, or Linux-only CI.
- PostgreSQL and native Windows blob storage are the runtime persistence boundary.
- Demo Mode now runs on loopback HTTP and is intended only for synthetic visual orientation.
- Demo Mode has explicit `demo/demo` credentials and automatic synthetic identity behavior. These are not production authentication. The coordinator queue reads DEMO-001 from the separate `eisc_demo` database, which `deploy/windows-native/Initialize-EiscDemoDatabase.ps1` creates and seeds; run it before `Start-EiscDemo.ps1`, and again after updating. It also prepares a billing line and reviewed evidence, so both seeded tasks can be closed and the Billing work and Supervision tabs have work. Saves use the ordinary recovery flow, sign-out ends the demo session until `demo/demo` signs in again, and the API accepts only requests from its own page.

## New objective

Proceed through M9-M16 in `docs/POST_M8_PRODUCT_ROADMAP.md` until a genuine blocker or owner decision is required.

The priority is to make the application fully functional with persisted disposable data:

1. Replace Demo Mode queue shortcuts with real PostgreSQL reads.
2. Build an administrator page for user creation, roles, account lifecycle, MFA reset, session revocation, and audit history.
3. Add safe disposable database reset, migration, seed, backup, restore, and blob consistency operations.
4. Complete the coordinator vertical slice.
5. Complete evaluation, staffing, supervision, billing, and reconciliation workflows.
6. Separate Demo Mode from production mode and harden configuration boundaries.
7. Run the complete interactive acceptance matrix.

## Non-negotiable constraints

- Preserve deterministic rules as authoritative.
- AI remains OFF. Do not add model calls, Ollama dependencies, corpus signing, or model-backed execution. The one exception, approved on 2026-12-29, is the separate synthetic trial in `src/EI.DraftTrial` (see `docs/M17_DRAFTING_TRIAL.md`). The application must not reference it.
- Do not use the long-lived runtime database for disposable acceptance tests.
- Every acceptance run uses a disposable database created from migrations and synthetic seed, with cleanup in `finally`.
- Destructive database actions must be disposable-only, explicitly confirmed, recoverable, and auditable.
- Never ship a shared production default account. `demo/demo` is allowed only in explicit loopback Demo Mode.
- Do not weaken production HTTPS, authentication, authorization, CSRF, tenant isolation, append-only history, audit, or blob-integrity controls to make Demo Mode work.
- Do not claim a gate passed without actual evidence.
- Use repository-local PowerShell and .NET tooling.
- Build and test after every substantial change.
- Preserve unrelated user changes.

## First task in the new chat

Inspect git status, the latest commits, `docs/roadmap.md`, `docs/POST_M8_PRODUCT_ROADMAP.md`, `docs/POST_M8_HANDOFF_PROMPT.md`, the current Demo Mode launcher, browser routes, API authorization boundaries, migrations, seed scripts, and existing qualification harnesses.

Then propose the concrete M9 implementation batch and begin it. Do not start by adding more certificate or infrastructure ceremony. The goal is a usable persisted application with a clear admin path and disposable lifecycle controls.
