# M4 - Coordinated implementation plan

Baseline:
519f025fd414c2e54688103d88bc34acc1d34b3a

Final accepted main CI: 49017239826.

The specification and approved roadmap remain authoritative.
These implementation batches do not amend milestone scope or
relax any acceptance criterion.

## M4.1 - MAF foundation

Pin Microsoft.Agents.AI.Workflows to exactly 1.28.0.

Authoritative references:

- https://www.nuget.org/packages/Microsoft.Agents.AI.Workflows/1.28.0
- https://github.com/microsoft/agent-framework/tree/dotnet-1.28.0
- https://learn.microsoft.com/en-us/agent-framework/concepts/workflows/executors

Use typed MAF executors, WorkflowBuilder and InProcessExecution.
Do not create a replacement workflow framework.

The initial disabled drafting graph is a policy implementation,
not a complete authenticated tool or durable job workflow.

Preserve the locked drafting.v1 prompt and schema.
The disabled response has a separate versioned schema.

No model provider, HTTP model client, telemetry exporter,
external collector or cloud credential may be registered.

The restored dependency graph must be reviewed and retained.
Runtime isolation must be demonstrated by existing socket tracing.

Complete authenticated CallContext and tool contracts before
exposing any authoritative workflow operation.

## Trusted execution boundary

M4 must not trust actor, agency, role or purpose headers.

The planned internal HTTP boundary uses locally provisioned
client certificates, verified against explicitly configured
trusted certificate identities and server-side account mappings.

Certificate possession alone does not grant case access.
Current account status, roles, assignments and purposes must
be checked by trusted server code and scoped repositories.

No caller-selected actor or role may become authoritative.

Use HTTPS. Do not allow forwarded certificate headers to
substitute for verified transport authentication.

M5 retains full local account onboarding, Argon2id/TOTP,
server-side browser sessions and CSRF integration.

No authenticated HTTP write endpoint may be enabled before
the boundary is implemented and qualified.

## M4.2 - Deterministic agents and tools

Implement the complete specified agent and tool catalog.

Use MAF orchestration with versioned contracts and typed
structured results.

Reuse ScopedEventRepository, ScopedRevenueRepository,
BillingCalculationRules, RevenueCycleRules and existing
historical persistence.

Extend the event repository coherently so an event, derived
task, durable response and audit evidence commit atomically.

Do not compose independent commits and describe them as
a single transaction.

Billing must resolve authoritative evidence and policy versions
inside the existing financial repository.

Explicitly fail closed for unavailable or unauthorized tools.
No placeholder may report successful authoritative work.

## M4.3 - Durable worker

Implement BackgroundService hosting actual MAF workflows.

Persist workflow identity, job identity, state, attempts and
terminal disposition. Use controlled ownership and recovery.

Retries must replay retained committed tool results instead of
duplicating business effects.

AI remains disabled throughout M4.

Exercise the actual disabled DraftingAgent and queue-drop path.
Persist the two required T08 audit events. Do not initialize
or contact a model runtime.

## M4.4 - Internal API

Implement the approved deterministic endpoints.

All writes require authenticated context, Idempotency-Key,
If-Match, scoped authorization, durable replay and audit.

Resolve line and case ownership from persisted state.

Use separate least-privilege runtime database credentials.
Do not run application repositories using migration-owner
or privileged database connections.

Implement authorized historical reads.

Explicitly defer complete audit exports, corpus ingestion,
AI drafting and other later-stage functionality.

Reject AI enablement during M4.

## M4.5 - Consolidated acceptance

Require actual API and MAF execution for event-to-task and T04.

T04 must derive five source events, 16 counted minutes,
two SC units, exactly 38.18 USD and zero speech visits.

T08 must exercise actual worker dispatch and persisted audit,
not just the disabled response.

Preserve all previously accepted scenarios and gates:

- Strict mutation threshold of 80 percent.
- Real PostgreSQL and MinIO acceptance.
- 10000 historical-preservation pairs.
- 1000 tenant-isolation probes.
- Immutable financial history and durable payment replay.
- Authorization balance and shared-sibling invariants.
- Audit-chain integrity.
- Linux socket-traced air-gap enforcement.
- All six required CI jobs.

T11 remains scheduled for M6.

No M4 merge or formal closure without explicit user approval.

## Release blockers

Microsoft lists .NET 9 support as ending November 10, 2026.

https://learn.microsoft.com/en-us/lifecycle/products/microsoft-net-and-net-core

Preserve the approved net9.0 target during M4.
A supported production runtime requires a separately approved
roadmap decision before production release.

Existing MinIO provenance, licensing, security maintenance
and signed-distribution blockers remain unchanged.

## Initial foundation disposition

The initial MAF foundation batch introduces an executable
disabled drafting graph and targeted integration tests.

It does not establish complete M4.1 acceptance, authenticated
business tools, durable worker behavior or T08 acceptance.