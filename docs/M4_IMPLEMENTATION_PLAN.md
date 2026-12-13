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

## Trusted tool and initial repository integration batch

Foundation checkpoint:
03e054a38394bdae92e7da9eb90dfb3db3a78d10

The pinned MAF 1.28.0 dependency restored successfully.
The complete solution built and four real MAF tests passed.

This batch establishes:

- Exact SHA-256 leaf-certificate identity mappings.
- Certificate validity, client-authentication usage and
  signature-usage checks.
- Server-derived account roles from the scoped database.
- Non-public CallContext construction.
- Purpose-specific coordinator and biller authorization.
- Initial DocumentationAgent, BillingAgent and RevenueAgent
  execution through genuine MAF workflows.
- Atomic event, follow-up task, receipt and audit persistence.
- Task creation permissions without task update/delete grants.

Certificate objects are not sufficient authentication by
themselves. The internal HTTP host must establish TLS
proof of private-key possession. HTTP endpoints remain
unenabled until the actual transport boundary is qualified.

Certificate pins and account mappings are provisioned by a
trusted operator, never accepted from a business request.

The role snapshot is derived from the database. Existing
repositories continue checking active accounts and current
case assignments when each transaction executes.

Follow-up commitments are explicitly structured human input.
A date is never inferred from free text. The event fact,
task identity, deadline basis and audit records retain source
provenance. The initial operation supports new coordination
events, not automatic rewriting of tasks during corrections.

Existing event receipts retain their original hash contract.
New follow-up receipts additionally bind the structured
commitment. Retransmission returns the original event and
task identities without creating duplicates.

The live M4 documentation persistence scenario runs after
the previously accepted live scenarios. It creates a distinct
synthetic event without replacing the historical E01 fixture.

This scenario does not replace the final mandatory
DEMO-001 E01-through-HTTP acceptance.

Remaining work includes the complete agent/tool catalog,
locked tool schemas, correction-aware task handling,
durable worker, disabled-AI queue audits, actual TLS
authentication, endpoint integration, stable HTTP response
contracts, least-privilege Compose configuration and
consolidated acceptance.

No full M4.1, M4.2, T08 or M4 acceptance is claimed from
a successful intermediate build.

## Durable disabled-AI worker batch

Trusted tools checkpoint:
1fa6182411c6b7904b8431a4b7eb25ab80fe4458

The complete solution built and five certificate-identity
tests passed. Actual TLS authentication and live persistence
qualification remained open at that checkpoint.

Implement the disabled-AI worker before completing the
remaining deterministic agent catalog. This is a sequencing
refinement within M4, not a change to milestone scope.

The M4 disabled queue uses two append-only SQL-managed tables:
draft_job and draft_decision. Both have forced tenant RLS.

New drafting admissions are rejected without inserting a
queue entry. The runtime database role has no INSERT privilege
on draft_job. Previously queued synthetic jobs are introduced
only by privileged disposable fixture preparation.

Draft decisions and audit records commit atomically.
The accepted agency history lock serializes short,
deterministic, model-free disposition transactions.

The BackgroundService invokes the real MAF DraftingAgent.
Terminal decisions are durable, immutable and excluded from
subsequent dispatch. Interrupted transactions roll back.

A dedicated noninteractive workflow_worker account is used
for system-generated drop audit records. It has no interactive
credentials and cannot authorize coordinator or biller tools.

Compose hosts receive a separate runtime connection string
instead of migration-owner credentials. The worker fails
closed if runtime credentials, agency or its provisioned
system identity are missing. No production credentials are
created or invented by this batch.

The live acceptance harness now requires both the M4
documentation persistence marker and the disabled-worker
persistence marker. Tenant fuzzing includes the new tables.

T08's local persisted behavior is qualified only when the
actual harness passes. Final T08 acceptance additionally
requires consolidated deterministic workflow behavior and
Linux socket-traced runtime isolation.

The general deterministic job dispatch system, remaining
agent tools, locked schemas, HTTP authentication and API
workflows remain within M4 and must still be implemented.

M4 remains open.

## Authenticated HTTP integration batch

Accepted disabled-worker checkpoint:
86f120a5b2e3f7d4bcef09e2312a1e9fbeee3fe7

Local live PostgreSQL and MinIO qualification passed.
The worker persisted exactly two disabled-AI audit records,
denied runtime model enqueue, and passed restart/replay.
All 10000 history pairs and 1000 tenant probes passed.

The next implementation batch connects actual HTTPS API
operations to the existing MAF and repository capabilities.

Kestrel establishes TLS private-key possession. Exact locally
provisioned SHA-256 leaf certificate pins map certificates to
account identities. Current roles and case assignments remain
subject to server-side database authorization.

The trust model does not retrieve external certificates or CRLs.
Revocation is by local removal of the trusted leaf mapping
and restart. Certificate lifecycle and operator provisioning
remain explicit production requirements.

No forwarded identity headers or client-selected roles are trusted.

Public health and status responses contain no case data.

All implemented business writes require a nonblank idempotency
key and a single strong quoted If-Match value. HTTP results
exclude internal replay flags and preserve committed outcomes.

The existing financial repository's ExecuteAsync contract
remains unchanged. ExecuteStableAsync preserves the original
stored outcome for HTTP replay.

Financial case and service identifiers are untrusted selectors
verified against persisted ownership and active assignments.

The initial billing-day API supports original calculation.
The dedicated safe refresh/day-binding contract remains open.

The initial historical read returns authorized event history,
not yet a complete multi-record case projection.

Actual Kestrel acceptance exercises synthetic certificates,
anonymous rejection, spoofed identity rejection, wrong roles,
wrong case assignments, required headers, invalid versions,
concurrent identical replays, conflicting retransmissions,
and persisted effects.

T04 uses the existing isolated financial acceptance case and
actual persisted verified evidence. The first calculation now
runs through HTTPS, MAF and the same revenue repository.
The subsequent accepted M3 transition tests remain in place.

The E01 HTTP scenario submits the fixture's event content
with a structured F4 follow-up commitment in DEMO-001.
It generates a new event identity and derived task without
overwriting the historical E01 record.

The existing network-none persistence runner uses the ASP.NET
Core 9 runtime image for local Kestrel execution.
Linux CI retains the actual socket tracing boundary.

Remaining M4 work includes full revenue endpoint qualification,
task closure, plan and consent operations, remaining agent
catalog, locked schemas, general durable deterministic jobs,
complete historical projections and consolidated qualification.

No production certificate, password, real claim transmission,
model provider or external service is introduced.

M4 remains open.

## Authenticated API qualification remediation

The initial live API acceptance attempt established real
Kestrel HTTPS startup and correct 401, 403, 400 and 428
responses for the initial negative controls.

The cross-case billing repository correctly denied access.
MAF wrapped the UnauthorizedAccessException in a
TargetInvocationException, which reached the HTTP boundary
as an unrecognized exception and resulted in HTTP 500.

The shared deterministic workflow boundary now unwraps
reflection invocation exceptions before preserving and
rethrowing the underlying exception.

No authorization requirements, repository checks,
certificate trust requirements or acceptance assertions
have been relaxed.

The live acceptance harness now retains runner output
incrementally, including output preceding abnormal process
termination. Both the Windows container runner and Linux
socket-traced runner retain their existing isolation.

Full live acceptance must pass before this implementation
checkpoint can be committed.

## Complete financial HTTP vertical slice

Authenticated API checkpoint:
52cbba00aa8c4983bd0775a259f563cdc7024e48

The MAF reflection exception propagation remediation passed
live qualification without relaxing authorization checks.
Actual HTTPS authentication, unauthorized and cross-case
rejection, T04, E01 event-to-task persistence, stable HTTP
replay, historical reads, and disabled-worker regression
passed. Historical preservation passed 10000/10000 and
tenant isolation passed 1000/1000.

This batch extends the actual financial HTTP qualification
to hold, release, submit, correct and refresh.

The previously accepted M3 scenarios remain the source
of financial evidence and expected outcomes.

The billing-day refresh operation binds the route date,
service, line, policy and rate versions to the existing
immutable calculation. Caller-selected snapshot substitution
is rejected inside the scoped revenue transaction.

The prior internal refresh contract remains compatible
with callers that omit all snapshot selectors.

Each newly qualified operation exercises anonymous rejection,
wrong-role rejection, required idempotency and version
headers, stale-version rejection, concurrent identical
HTTP retransmission and conflicting-key rejection.

Revenue transitions additionally exercise cross-case
rejection. Refresh exercises wrong-day, wrong-policy
and wrong-rate rejection.

Each applied operation must produce exactly one new
financial revision despite concurrent retransmissions.
Only submission may consume authorization units.
None of these operations may post a payment.

The existing direct repository remittance, reconciliation,
durable replay and historical reconstruction checks remain.

The existing T06 expected paid and correction amounts remain
unchanged. No billing or revenue rule is modified.

Submission is a local financial state transition backed by
existing approved evidence. No claim is transmitted.

Successful qualification completes the currently implemented
financial API vertical slice, not the entire M4 milestone.

Remaining work includes the deterministic agent/tool catalog,
task closure, plan and consent operations, audit and
administrative endpoint boundaries, locked schemas, general
durable deterministic orchestration, and final consolidated
acceptance with Linux socket tracing.

M4 remains open.

## Coordinator task lifecycle

Accepted financial API checkpoint:
f0e810679b4dff6d68986a1aa735c32af47f83ad

Financial hold, release, submission, correction and refresh
passed through HTTPS, MAF and the existing scoped repository.
T04, T06, T09, E01, disabled-worker, historical and tenant
isolation regression qualification passed.

This batch completes the coordinator follow-up lifecycle.

Case history now returns the authenticated coordinator's
tasks alongside authorized historical events. Both are
retrieved in one scoped database transaction.

A coordinator follow-up may be closed only against an
explicit current completion event authored by the assigned
coordinator and containing the structured task reference.

The original source event and completion event must remain
current when the task closure transaction executes.

Generic coordinator attestation does not establish a first
visit, signed clinical evidence or consent. Those task
categories retain their independent evidence requirements.

Task closure uses an immutable, tenant-scoped receipt.
Receipt, status change and chained audit commit atomically.
The database role receives UPDATE permission on only the
two closure-related task columns. A database trigger guards
the exact open-to-closed transition and receipt binding.

The public version advances from 1 to 2. Retransmission
returns the original receipt without repeating closure.
A different request with a retained key is rejected.

Historical projections use closure known time and retain
the previously open task state. Seeded closed tasks use
their original evidence-known timestamp.

The current historical projection contains events and
coordinator-owned tasks. Plans, consent and other
multi-record projections remain outstanding.

Correction of evidence after an already committed task
closure requires explicit correction-aware review handling;
this batch does not automatically reopen closed tasks.

The live acceptance harness exercises the complete
E01-to-follow-up-to-completion-to-closure workflow using
actual TLS, MAF and PostgreSQL. New receipt storage is
included in tenant fuzzing.

The remaining agent catalog, plan and consent operations,
specialized task evidence flows, audit/admin boundaries,
general deterministic worker dispatch, locked schemas and
final Linux socket-traced qualification remain required.

M4 remains open.

## Verified plan and consent binding

Accepted task lifecycle checkpoint:
e850cd23dd271861319075ef7b34bd62d36b311d

Coordinator task retrieval, explicit completion evidence,
immutable closure receipts, historical task projection and
concurrent closure replay passed live qualification.

This batch adds ReviewAgent plan version binding and
EvaluationAgent service-specific consent binding through
actual HTTPS and MAF.

The document endpoints accept an existing evidence identity
and the required idempotency/expected-version headers.

The separately trusted evidence registration stores the exact
approved document payload and source blob binding. Runtime
database credentials cannot insert or modify this evidence.

An active, independently assigned supervisor must be bound
to the evidence. The calling coordinator must hold the
explicit plans or consents assignment in addition to the
existing case authorization.

Document versions and receipts are append-only. A database
trigger binds runtime document inserts to the exact approved
payload and receipt. Receipt, document and audit commit
within the same transaction.

Consent versions remain service-specific. Revocation binds
to the original scope and cannot expand it.

Document binding never updates an existing service,
authorization, financial revision or payment.

Historical case queries return the latest document version
known at the requested cutoff, restricted by the current
document assignments.

The live test uses fictional evidence registered by the
disposable privileged fixture and actual verified MinIO
blobs. This does not constitute a production signature
verification, document ingestion or supervisor review UI.

The full ReviewAgent and EvaluationAgent tool catalogs,
authorization-change approval workflow, specialized task
evidence workflows, other deterministic agents, general
durable orchestration, complete locked tool contracts and
remaining endpoint boundaries still require implementation.

Final Linux socket-traced qualification remains outstanding.

M4 remains open.

## Verified document bootstrap remediation

The initial document acceptance attempt failed in the
existing schema smoke test before runtime role provisioning.

The verified-document trigger referenced eisc_runtime
by name before that role existed.

The trigger now resolves the role with to_regrole and
handles an absent role safely during database bootstrap.

Once provisioned, runtime role members remain subject to
the existing exact verified-payload and receipt checks.

No runtime grants, evidence requirements, authorization
assertions or acceptance criteria have been relaxed.

The existing SQL smoke-test ordering remains unchanged.

SQL script output is now captured incrementally alongside
the previously implemented live C# runner diagnostics.

The complete acceptance harness must pass before commit.

## Operational workflow intelligence

Accepted verified-document checkpoint:
b0376c7099cb7b2e1eba886ad6df48f5f428a6a9

Verified plan and consent binding passed through actual
HTTPS, MAF and PostgreSQL after correcting the migration
bootstrap role lookup. Historical, financial and assignment
isolation regression gates passed.

This batch adds current operational stage decisions through
the authenticated GET /cases/{id}/workflow/{stage} endpoint.

IntakeAgent uses the original referral date and explicitly
applicable persisted policy snapshots for referral deadlines.

EvaluationChecklistAgent implements the checklist decision
portion of the EvaluationAgent responsibility using the
existing EvaluationRules health-evidence rule.

StaffingAgent retrieves service-specific first-visit evidence
and task state. A proposed appointment does not establish a
confirmed first visit, and special instruction does not close
a speech first-visit task.

TransitionAgent uses the existing TransitionRules schedule
and notification decisions, persisted policy and birth date,
written opt-outs, and current transition task state.

An unverified recorded opt-out blocks notification pending
verification. A verified opt-out blocks notification while
permitting other transition work. Corrections cannot silently
remove an opt-out safeguard.

Each stage requires explicit current coordinator assignment
in addition to the existing case and account authorization.

Stage evidence is registered through a separate trusted
boundary. The runtime role receives SELECT only.

The endpoint returns current decisions, not a historical
reconstruction of mutable service state.

Stage decisions emit audit records but do not change service,
task, authorization, consent or financial state. The separate
write workflows retain their existing idempotency requirements.

The additional policies and registered evidence in the
acceptance harness are explicitly fictional qualification
inputs, not authoritative production policy or clinical
signature verification.

T01, T02, T03 and T07 are exercised through actual HTTPS,
MAF and live PostgreSQL with negative authorization controls
and positive/negative evidence controls.

This is a partial agent-catalog implementation, not complete
operational write support. Remaining work includes intake
creation and assignment, specialized task and staffing
transitions, evaluation follow-up writes, change routing,
transition workflow writes, general deterministic worker
dispatch, audit/admin boundaries and locked tool contracts.

Final M4 and Linux socket-traced qualification remain open.

## Specialized evidence-backed task lifecycle

Accepted operational stage checkpoint:
f09f08c7ce6d23ab0bf4fdab58825ac1b732d6a0

Intake, evaluation, staffing and transition stage decisions
passed through actual HTTPS, MAF and PostgreSQL, including
T01, T02, T03 and T07.

This batch extends the existing CaseTaskAgent and task
closure endpoint to confirm_first_visit and
obtain_signed_health_evidence tasks.

Coordinator follow-up semantics and receipts remain compatible.

Specialized closures require the appropriate current stage
assignment and independently registered evidence bound to
the exact case, event, source blob and, for first visits,
service identity.

The first-visit event must contain an actual completed
interval. A generic coordinator attestation, proposed
appointment or unrelated health document cannot qualify.

The existing runtime principal cannot register evidence.
No additional evidence-write or service-update grant is added.

Specialized closure receipts are immutable and uniquely
consume their evidence registration. The database closure
trigger independently enforces evidence category and scope.

Staffing projects first-visit status from the immutable
confirmation without rewriting service or authorization rows.

A later correction invalidates the current first-visit
confirmation and surfaces a review requirement. The original
closure receipt and historical task state remain preserved.
Automatic task reopening and replacement-confirmation
resolution are not implemented by this batch.

The acceptance fixture registers fictional evidence using
the privileged test boundary and actual MinIO blobs.
Production evidence acquisition remains unqualified.

Remaining work includes intake creation and assignment,
staffing search/offer/choice tools, evaluation follow-up
creation, authorization change routing, transition writes,
AuditAgent and administrative endpoints, general durable
deterministic orchestration, locked contracts and final
consolidated qualification.

M4 remains open.

## Staffing operational write workflow

Accepted specialized task checkpoint:
d52c7c0b326c5eed5a761d49ec4ea8e00cab399e

Verified first-visit and signed-health task closure,
historical task preservation, independent service
projection and correction review passed.

This batch adds open search, reported provider offer,
reported family choice and pre-first-visit replacement
search through StaffingAgent and actual authenticated HTTPS.

Each action requires a current staffing assignment,
an exact service, a current coordinator-authored event,
an expected revision and an idempotency key.

Staffing actions are append-only, and their event identities
and revisions are unique. The committed response is retained.

Supporting event corrections surface a review requirement
and block new staffing transitions pending resolution.
Historical staffing action rows remain unchanged.

Reported family choice is not verified signed consent.
A reported provider offer does not establish credentials,
clinical authorization or actual service delivery.

No service, authorization, consent, task or financial row
is modified by this workflow. Actual first-visit confirmation
remains governed by the specialized evidence-backed closure
workflow.

Replacement search in this batch applies before a confirmed
first visit. Replacement of a provider already delivering
services requires a separate evidence-backed lifecycle.

Live qualification reuses the existing synthetic case and
all prior acceptance properties. The new staffing table is
included in tenant isolation fuzzing.

Remaining work includes intake creation and assignment,
evaluation follow-up creation, authorization change routing,
transition writes, staffing correction resolution, AuditAgent,
administrative boundaries, general durable orchestration,
locked tool contracts and consolidated qualification.

M4 remains open.

## Intake and evaluation task creation

Accepted staffing checkpoint:
035c065be94e7ca7a37f2d0f54e554199f68cf72

Staffing search, provider offer, reported family choice,
replacement search and correction review passed.
All prior live acceptance gates remained green.

This batch implements StartReferralClock,
ScheduleFirstContact and evaluation AssignFollowup
through actual MAF workflows and authenticated HTTPS.

Referral scheduling creates four policy-bound tasks:
initial contact, initial appointment, MDE packet and
day-45 plan meeting. Every calculation uses the original
referral date and applicable persisted policy snapshots.

The application represents a calendar deadline at the
end of the agency-local due date. This is a task
representation convention, not a new legal deadline rule.

Missing signed health evidence permits an evaluation
follow-up task referencing the existing packet deadline.
Sufficient evidence prevents unnecessary task creation.

Only the current assigned coordinator with explicit
stage authorization may establish these schedules.

The schedule receipt, newly created tasks and audit
commit together. Exact replay returns retained results.
A different key cannot restart an established schedule.

The current implementation supports one initial
schedule per case and operation. Reassignment,
rescheduling and recurrence require separate explicit
workflows rather than resetting the referral clock.

Qualification uses a distinct fictional referral
provisioned by the privileged fixture. It does not
qualify production case creation or coordinator
assignment. The existing first-contact, appointment,
packet and meeting tasks still require their own
evidence-backed completion workflows.

All previously successful live acceptance properties
remain mandatory. Tenant isolation includes the new
immutable scheduling receipt table.

Remaining work includes intake creation and assignment,
remaining review and transition writes, correction
resolution, AuditAgent, administrative boundaries,
general durable orchestration, locked tool contracts
and final consolidated qualification.

M4 remains open.

## Verified referral admission and initial assignment

Accepted referral task checkpoint:
4ad8be6181ebf14179c795403cabe71bf921658f

Policy-bound referral task scheduling and missing-health
follow-up creation passed. All previously successful live
acceptance gates remained green.

This batch implements initial CreateCase and AssignCoordinator
through IntakeAgent, actual HTTPS and scoped PostgreSQL.

The independently registered referral identifies the exact
child, original referral date, case identity, coordinator,
reviewer and source blob.

The caller cannot substitute these values or independently
grant assignment scope. Only the designated active
coordinator may admit the approved referral.

Case creation, initial assignments, immutable admission
receipt and chained audit commit atomically.

The initial assignments are limited to events, intake and
evaluation. Other stage and document access remains subject
to separate authorization.

Database triggers independently bind runtime case and
assignment inserts to the approved registration and receipt.
Runtime credentials cannot register referral evidence or
update cases and assignments.

Exact replay returns the retained response under current
authorization. Duplicate admission under a different key
is rejected. The initial admission model permits one
registered referral per child and referral date; ambiguous
same-day referrals require separate review.

The actual referral task workflow is then exercised against
the newly admitted case. The task schedule is a separate
idempotent transaction and does not reset the original clock.

The qualification fixture supplies fictional approved
referral evidence and a verified MinIO blob. Production
evidence ingestion and reviewer approval interfaces remain
unqualified. Existing coordinator reassignment and case
closure are not enabled by this batch.

Remaining work includes review/change routing, transition
writes, AuditAgent, administrative boundaries, general
durable worker orchestration, locked tool contracts,
correction resolution and final consolidated acceptance.

M4 remains open.

## Referral admission trigger remediation

The initial intake qualification failed during the
existing privileged synthetic database seed.

PostgreSQL superusers satisfy pg_has_role membership
checks regardless of explicit role grants. The referral
case and initial assignment guards incorrectly treated
the privileged seed principal as an application runtime
principal.

Both triggers now explicitly distinguish superusers
before performing the bootstrap-safe runtime role lookup,
consistent with the previously qualified document guard.

The existing nonprivileged runtime principal checks,
verified referral binding, limited initial assignment
scopes, immutable receipts and database rejection
requirements remain unchanged.

The existing migration and seed ordering is preserved.

Consolidated acceptance must still demonstrate that
the application runtime cannot admit an unapproved case,
grant an unauthorized assignment, or register its own
verified referral evidence.

No acceptance criteria are waived.

## Review routing and transition planning

Accepted intake admission checkpoint:
a8b041845d6480379af354f8298d2e48ec3ff328

Verified referral admission, atomic initial assignment,
database guard rejection and subsequent referral scheduling
passed all live acceptance and regression gates.

This batch adds ReviewAgent RecordChangeRequest and internal
RouteToEIOD recording, plus TransitionAgent PlanTransition.

A verified parent-signed change registration must bind the
exact case, service, event, original authorization version
and independently reviewed evidence.

The existing AuthorizationRules determine the disposition
of a signed request with no approved change. The original
authorization remains unchanged. Internal routing is not
an external EIOD submission or authorization approval.

Transition planning persists the existing deterministic
schedule and notification decision. A verified or pending
written opt-out continues to block notification while other
transition work remains available.

The retained transition plan is a known-time decision,
not a standing authorization to disclose information.
Future notification or transfer actions must re-evaluate
current consent, evidence and opt-out restrictions.

Immutable workflow receipts, expected revisions, current
case assignment, stage authorization and chained audit are
required. Exact concurrent replay retains the original
response.

Qualification uses fictional verified evidence and the
existing synthetic case. T10 pending-change preservation
is exercised through HTTPS and MAF; approved replacement
authorization and historical visit linkage remain open.

This batch does not send notifications, transmit packets,
apply authorization changes, discharge cases or resolve
corrected evidence. These operations are not qualified.

Remaining work includes approved authorization changes,
historical visit linkage, transition completion operations,
correction resolution, AuditAgent, administrative boundaries,
general durable deterministic worker dispatch, locked
contracts and consolidated qualification.

M4 remains open.

## Approved authorization versioning

Accepted review and transition checkpoint:
65cc527159571f819a7b6b88fdad7dc4bc126de1

Verified parent change requests, internal EIOD routing,
original authorization preservation and transition planning
passed all live acceptance and regression gates.

This batch registers a separately verified approval and
appends its exact replacement therapy authorization version.

The approval binds the original authorization version,
signed change evidence, routed request, approval document,
reviewer, approved terms and effective date.

The existing AuthorizationRules evaluate the approval
before the replacement version can be persisted.

An immutable receipt, replacement authorization and audit
commit together. The independent database trigger requires
an exact approval and receipt binding.

The runtime cannot register its own approval evidence or
rewrite authorization history.

Historical authorization selection distinguishes the
business-effective date from the system-known cutoff.

The original service authorization pointer remains
unchanged. The dedicated historical authorization query
selects the applicable approved replacement.

This batch permits one replacement of the original therapy
authorization. Further changes require explicit lineage
extension. It does not extend the service-coordination
billing calculation to therapy services.

All existing service records and financial snapshots remain
unchanged. Historical authorization selection is qualified;
explicit prior-visit associations, downstream therapy
billing integration and approval correction resolution
remain separate capabilities.

Qualification uses fictional independently registered
approval evidence and actual HTTPS, MAF and PostgreSQL.

Remaining work includes transition completion operations,
explicit prior-visit linkage, AuditAgent, administrative
boundaries, deterministic worker dispatch, locked contracts,
remaining correction resolution and consolidated acceptance.

M4 remains open.

## Authorization workflow compilation remediation

The initial authorization approval build reported CS8714
because AuthorizationReviewWorkflow did not propagate the
DeterministicWorkflow notnull generic constraints.

Both input and output constraints were corrected and
verified through source readback and a successful
non-incremental complete solution build.

No nullable warning suppression, database grant,
authorization rule or acceptance criterion was changed.
Consolidated runtime qualification remains mandatory.

## Historical visit linkage and transition completion

Accepted authorization approval checkpoint:
c3c57efea8be28ed98ee04e726f55f25a13c42ee

Verified replacement authorization, effective-date and
known-time selection, database insert guards and T10
passed all consolidated regression gates.

This batch implements ReviewAgent LinkPriorVisits and
TransitionAgent notification recording, consent-bound
packet transfer recording and independently approved CloseEI.

Prior visits retain exact original plan and authorization
versions. Visits that require a replacement authorization
version are rejected for explicit review. No historical
visit association automatically creates a bill or confirms
a first visit.

Notification and packet transfer record independently
verified evidence of completed external actions. They
perform no external communication or document transmission.

The initial transfer scope is limited to the explicitly
consented transition_summary field, named CPSE recipient
and written channel. Current opt-out and consent checks
fail closed. The retained transition plan does not itself
authorize disclosure.

Closure requires independently registered approval,
resolved notification disposition and no open operational
tasks other than notification work blocked by verified
written opt-out.

The case status changes from open to closed only through
the guarded closure receipt transaction. Closure status
history is reconstructed from the immutable receipt.
Historical event corrections remain possible, but new
operational writes are blocked by database guards.

No existing financial records or authorization versions
are altered. Billing and historical reconciliation remain
available for their original scoped purposes.

The acceptance fixture is synthetic. Production evidence
ingestion, external notification transport, reopening,
correction resolution, multi-version visit linkage and
general packet assembly remain unqualified.

Remaining major work includes durable deterministic
worker orchestration, AuditAgent, administrative boundaries,
locked tool contracts, residual catalog coverage review
and consolidated M4 acceptance.

M4 remains open.

## Durable deterministic worker orchestration

Accepted operational completion checkpoint:
3d3b96cda73c1f380a3731e6238e0401c5713767

Source readback was performed against the uploaded
M4-Worker-Source.zip archive. Its acceptance JSON SHA256
matched the reported completion checkpoint.

This batch introduces immutable workflow jobs, claim
attempts and terminal outcomes.

The initial allowlisted worker catalog supports intake
referral scheduling, evaluation health follow-up and
transition planning through existing qualified MAF agents.

Admission requires current authenticated coordination,
case assignment, explicit operation scope, expected version
and an idempotency key. Admission replay returns the same
job identity and original known time.

The original business tool key is derived once from the
persisted job identity and reused on every execution attempt.

EI.Worker hosts both the existing disabled drafting worker
and the deterministic workflow worker.

The worker has a distinct noninteractive system identity.
It rechecks the original requester's current active account
and invokes the existing authorization-enforcing repositories.

Agency history locking serializes claim transactions.
Each attempt has an immutable token and bounded lease.
Only the current unexpired attempt can record completion.
Expired attempts can be recovered; after three attempts
the recovery limit produces a needs-review disposition.

Unexpected infrastructure failures do not reset the
business request or fabricate successful completion.
Ambiguous application conflicts require review.

The acceptance test explicitly simulates interruption
after business commit and before terminal completion by
leaving a claim unfinished. A new actual BackgroundService
instance recovers through the original business receipt.

This is a controlled interruption-window qualification,
not an operating-system process-kill test.

Requester admission, worker claim and worker outcome
retain distinct audit attribution. Business writes retain
the original authenticated requester identity.

The existing application/database runtime trust boundary
is preserved. Separate database credentials for API
admission versus worker claims are not introduced here.
Compromise of a trusted runtime database principal is
outside this queue's tested authorization boundary.

The first catalog does not automatically queue every
existing synchronous agent operation. Unsupported operations
fail closed. No model job can be enqueued by this mechanism.

The remaining work is AuditAgent and administrative
boundaries, locked tool contracts, residual catalog and
security review, and consolidated M4 acceptance including
Linux socket tracing and all required CI jobs.

M4 remains open.

## AuditAgent and administrative boundaries

Accepted durable deterministic worker checkpoint:
4bfed3f5ac41973916feda9fd0661b8ec71554d9

Authenticated admission, MAF worker dispatch, controlled
interruption recovery, execution reauthorization and stale
claim rejection passed all local regression gates.

This batch wires the remaining non-AI endpoints from
specification section 7.

POST /exports/audit-packet:
A supervisor requires an explicit current case-level
audit_export assignment. AuditAgent executes through MAF
and checks audit-chain integrity. No packet, manifest,
document contents or release is produced. The response
explicitly reports the M7 implementation boundary.

POST /admin/corpus/import:
An active administrator may submit a canonical bundle
SHA256 identity. No path, URL, document content, signature
verification, corpus installation or policy mutation
is performed by this boundary.

POST /admin/features/ai:
An active administrator may request an explicit boolean
state. True is rejected during M4. False confirms the
existing disabled state without changing configuration.

Every authorized boundary decision records an immutable
request receipt and chained audit in one transaction.
Exact replay returns the same disposition, status code
and original known time. Conflicting reuse is rejected.

Current role and assignment authorization are checked
again before replay. Database guards independently bind
receipt inserts to the appropriate role and case scope.

The tests exercise real HTTPS certificate authentication
using separate coordinator, biller, supervisor and admin
accounts. No production credentials are created.

BuildPacket, HashManifest and LogRelease remain safely
unavailable beyond the qualified audit preflight.
Complete packet generation, release and retention are
M7 responsibilities. AI enablement and drafting remain
unavailable in M4. Corpus installation is not qualified.

Remaining work:
- Locked agent and tool contracts.
- Residual catalog and security coverage review.
- Consolidated qualification and Linux socket tracing.
- PR review, all six CI jobs and authorized formal closeout.

M4 remains open.

## Versioned agent and tool contract governance

Accepted administrative boundary checkpoint:
7bc37a654a34c080cb8fc002e9d9dbec13ea3d24

The explicit M4ToolContracts catalog associates each
supported tool entry point with its agent, implementation,
operation descriptions, purpose, execution mode and
versioned deterministic instruction document.

Input and output JSON serialization schemas are derived
from compiled .NET types using the .NET 9 schema exporter.
Infrastructure arguments, including trusted CallContext,
repositories and cancellation tokens, are excluded from
business input schemas.

Each embedded schema is a standalone schema document.
The catalog itself is not a single combined JSON Schema.

The catalog is descriptive metadata, not an executable
reflection-based tool dispatcher or authorization token.

The operation descriptions document capabilities.
They are not additional callable operations.

The initial m4-tools.v1.json snapshot is explicitly
generated and committed once. Ordinary integration
tests regenerate the metadata in memory and reject drift
against the committed lock. Instruction content hashes
also participate in this comparison.

The disabled drafting result retains the strict constant
ai_disabled=true contract.

No model adapter, business transaction, API response DTO,
database permission or operational rule is changed.

These serialization schemas do not replace domain rules,
conditional operation constraints or runtime validation.
In particular, nested JsonElement result projections
require additional semantic coverage.

The versioned instructions describe compiled deterministic
behavior. They are not sent to an LLM.

This checkpoint establishes the initial tool contract
inventory and drift gate. It is not by itself a claim of
complete specification section 5.2 compliance.

Remaining closeout work:
- Review the actual tool catalog against every named
  specification capability, identifying combined tools,
  qualified implementations and deferred effects.
- Review API replay and worker trust boundaries.
- Qualify any mandatory residual gaps.
- Run consolidated M4 acceptance including prior
  mutation, persistence, tenant and air-gap gates.
- Obtain all six PR CI job passes and explicit acceptance.

M4 remains open.

## JSON schema exporter remediation

The initial contract-lock generation failed because the
JsonSerializerOptions instance had no explicit
TypeInfoResolver when JsonSchemaExporter marked the
options read-only.

DefaultJsonTypeInfoResolver was explicitly configured.

The existing web serialization conventions, declared
tool catalog, instruction hashes and drift comparison
requirements remain unchanged.

The initial schema lock is created only when absent.
Existing locks are never regenerated during recovery or
ordinary integration testing.

No application business behavior or authorization
boundary was changed by this correction.

Fresh consolidated live runtime qualification remains
required before M4 acceptance.

## Final compliance remediation

The published contract checkpoint
9239300fb3f7b86f005bba616f66cbf8593791a6
was reviewed against the actual source and specification.

The bounded corrective batch closes new authorization
admission after case closure, preserves authorized
stage-task replay, enforces explicit administrative JSON
invariants and qualifies the worker recovery limit.

See M4_FINAL_COMPLIANCE_REVIEW.md for the capability
mapping, retained limitations and proposed specification
and roadmap clarifications.

Neither the MAF decoration clarification nor the proposed
signed corpus milestone allocation has been approved.

The existing tool contract lock is unchanged.
Fresh consolidated qualification remains mandatory.

M4 remains open.

## Approved clarifications and final acceptance

The user approved both proposed specification clarifications
on 2026-12-12 following the successful residual compliance
remediation checkpoint.

Typed deterministic MAF executors and locked contracts are
approved for non-model agents. Model-facing function tools
remain required for M6 drafting.

Complete signed offline corpus installation is assigned
to M6 before drafting qualification. Release verification
is assigned to M8. The M4 import boundary remains fail closed.

The final compliance review, specification, roadmap,
README and handoff reflect these approved decisions.

Earlier pending-approval statements in this implementation
history are superseded by this explicit authorization.

Implementation expansion stops at this boundary. Proceed
with consolidated local qualification and exact-candidate
PR CI, retaining the existing strict mutation methodology,
historical safeguards, tenant isolation and air-gap tests.

This qualification phase has now completed. See the formal
closeout below. Earlier open-milestone and pending-approval
statements are retained as historical checkpoints only.


## Formal M4 closeout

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
