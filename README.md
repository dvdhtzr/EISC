# EISC — Early Intervention Service Coordinator

An air-gapped, single-agency workflow tool for New York City Early Intervention
coordinators, evaluators, supervisors and billers. Tracks one authorized
service from referral through first visit, preserves evidence for audit, and
supports an off-by-default AI drafting feature for already-logged contacts.

Built on **Microsoft Agent Framework (.NET 9)** with **local Ollama models**.
The running system makes **zero outbound HTTP calls**.

## Status

| Milestone | Scope | Status |
|---|---|---|
| **M0** | Repository skeleton, CI, roadmap, prompt and schema registry | **Accepted and closed (#1, #2)** |
| M1 | Domain model, rule engine (deadlines, consent), T01/T03/T05/T07/T10 | **Accepted and closed (#4)** |
| M2 | Data layer, bi-temporal store, DEMO-001 seed | **Accepted and closed (#6, #7)** |
| M3 | Billing and revenue cycle, T04/T06/T09 | **Accepted and closed (#8, #9)** |
| M4 | Microsoft Agent Framework wiring (no LLM), T08 | **Accepted and closed (#10)** |
| M5 | React UI against real data | Authorized after final M4 closeout CI |
| M6 | Signed offline corpus installation and local Ollama drafting, T11 | Not started |
| M7 | OMIG-style audit export, retention, parent inspection | Not started |
| M8 | Packaging, backup and air-gap release bundle | Not started |

M0 acceptance evidence: [PR #2](https://github.com/dvdhtzr/EISC/pull/2) and [all six passing CI jobs](https://github.com/dvdhtzr/EISC/actions/runs/48978775680).

M1 acceptance evidence: [PR #4](https://github.com/dvdhtzr/EISC/pull/4), [passing CI](https://github.com/dvdhtzr/EISC/actions/runs/48987646109), and a strict mutation kill rate of 81.6265%.

M4 acceptance evidence: [PR #10](https://github.com/dvdhtzr/EISC/pull/10),
[implementation PR CI](https://github.com/dvdhtzr/EISC/actions/runs/49104106048),
and [implementation main CI](https://github.com/dvdhtzr/EISC/actions/runs/49105342172).
39 unit tests, 244 integration tests, 88.4564% strict mutation
kill rate, live persistence, historical preservation, tenant
isolation and Linux socket tracing passed.

Full milestone acceptance criteria: [docs/roadmap.md](docs/roadmap.md).

## Repository layout

```
/src          .NET 9 solution — Domain, Rules, Data, Blobs, Agents,
              Api, Worker, Ingest, Export, Shared, Tests.Unit, Tests.Integration
/web          React 18 + TypeScript + Vite frontend
/deploy       docker-compose.yml, Dockerfiles, .env.example, install/backup scripts (M8)
/docs         spec.md, roadmap.md, HANDOFF_PROMPT.md, prompt and schema registry
/tests        Acceptance-test fixtures (EI_Synthetic_Cases.json)
/.github      CI workflow (build, unit, integration, air-gap, compose-config)
```

## Working on it

- Specification: [`docs/spec.md`](docs/spec.md).
- Roadmap with milestone acceptance criteria: [`docs/roadmap.md`](docs/roadmap.md).
- Handoff prompt for a new session or developer: [`docs/HANDOFF_PROMPT.md`](docs/HANDOFF_PROMPT.md).

## Local prerequisites

- .NET SDK 9.0
- Node.js 20
- Docker Engine or Docker Desktop

## Quick start (M0)

```bash
# Build the solution
dotnet restore src/EI.sln
dotnet build src/EI.sln

# Run unit tests and implemented acceptance scenarios
dotnet test src/EI.Tests.Unit/EI.Tests.Unit.csproj
dotnet test src/EI.Tests.Integration/EI.Tests.Integration.csproj

# Build the web skeleton
cd web && npm ci && npm run build && cd ..

# Validate the compose stack (no services started in M0)
cp deploy/.env.example deploy/.env  # edit before any real use
docker compose -f deploy/docker-compose.yml --env-file deploy/.env config
```

## Air-gap guarantee

The target deployment platform is Windows-only. The current retained air-gap
evidence includes Linux-backed qualification infrastructure and is historical
until the approved Windows-only platform migration is complete. See
[`docs/WINDOWS_ONLY_PLATFORM_MIGRATION.md`](docs/WINDOWS_ONLY_PLATFORM_MIGRATION.md).

The running appliance never calls the public internet. It is enforced three ways:

1. All five services use a single `internal: true` Docker network. No service
   has a second network that provides external egress.
2. Only `web` publishes a port, bound to `127.0.0.1` on the host in M0.
   Agency LAN access must preserve the internal-only network boundary.
3. CI runs the integration suite in a private network namespace with only
   loopback, for both IPv4 and IPv6. A socket trace detects attempted external
   destinations even if application code catches the connection error.
   CI also validates the normalized Compose network and port configuration.
   Actual deployment connectivity and end-to-end AI-OFF behavior remain to
   be qualified under the roadmap; M0 and M1 have passed their respective acceptance gates.

Model weights, container images and the signed government-document corpus
arrive through an offline bundle produced by an operator-side tool. See the
spec §10 for the pipeline.

## AI on/off

During M4, AI enablement is unavailable and the authenticated
administrative API fails closed on attempts to enable it.
The configuration toggle described below applies to the
future qualified M6 implementation.

The drafting feature is **off by default**. An admin can toggle
`Features__AiEnabled` at the environment level. When off, no model call is ever
made, no model process is contacted, and any queued job is dropped with a
logged reason. See T08 in [`tests/acceptance/EI_Synthetic_Cases.json`](tests/acceptance/EI_Synthetic_Cases.json).

## License

TBD.
