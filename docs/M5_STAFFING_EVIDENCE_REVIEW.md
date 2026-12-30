# M5 independent staffing evidence review

Since M19 the same review is also possible
[in the browser](M19_DECISION_MAKERS.md), under the same rules.

## Operator boundary

A currently enrolled, explicitly assigned supervisor uses an
individually bound, non-owner offline packet-operator database
login. The browser runtime cannot insert review records. It can only
run the checked functions of the Evidence page.

Timing-source review additionally requires explicit consent scope.
The supervisor must not be the author of the report under review.

The operation registers an independently inspected original
source against an exact case, service, report event and
classification. It does not extend the MDE packet classification
or its one-root document rules.

## Operation

Run the offline operator within the authorized local environment:

    dotnet run --project src/EI.Ingest -- staffing-review

Select the exact case, service, report source event, and classification
shown in the coordinator workspace.

Supported classifications:

- parent_signature
- written_consent
- projected_initiation
- later_projection
- device_applicability
- delivery

Provide the actual original source and a new file path in a
protected local review directory. The operator creates a protected
inspection copy and presents the exact immutable reported facts and
source hash.

Inspect that exact copy with an approved offline viewer. Record an
explicit verification or rejection and a meaningful finding.
Retain the request identifier and expected prior review version
for exact replay after an uncertain outcome.

A later evidence review creates another version. It does not
overwrite the original review or original report.

## Interpretation

An object integrity check does not independently establish the
truth of a reported fact. That determination is the assigned
reviewer's responsibility.

All required ordinary timing anchors must have current, independently
verified evidence before the ordinary date receives the
evidence-reviewed designation.

Conflicts, missing policy, device applicability and later projections
remain subject to policy review. No exception is automatically
approved and no existing deadline is replaced.

A reported resumption does not clear an interruption until the
exact resumption report is independently reviewed. This does not
automatically reconcile a separate provider-specific departure.

No review closes a clinical task, creates a verified first-visit
receipt, changes consent or authorization, or authorizes billing.

Production policy approval, protected operator provisioning,
source handling and retention remain mandatory.

AI remains OFF.
