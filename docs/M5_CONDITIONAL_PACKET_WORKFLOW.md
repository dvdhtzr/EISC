# Conditional MDE packet workflow

Original brief: pages 6 and 26.
Implementation package: M5-R3.1C2.

The six base requirements remain unchanged.

Additional classifications:
- Telehealth consent.
- Delay documentation.
- Outside evaluation.
- Family-directed assessment.

Each conditional requirement starts undetermined.

The authorized offline operator receives the actual
submission checklist. An independently authorized reviewer
inspects and verifies its exact registered content.

Using the existing EI.Ingest application, the reviewer
selects the `applicability` command and a conditional
classification.

Record:
- Stable request identifier.
- Expected applicability version.
- Current verified checklist identifier.
- Exact inspected checklist copy.
- Required or not applicable.
- Evidence-based reason.
- Explicit confirmation.

Retain the original request identifier and expected version
when retrying an uncertain operation.

Required items need their own independently verified
supporting document through the existing receive, inspect
and review commands.

Telehealth and family-assessment evidence and decisions
require separate consent scope.

Non-applicability is never inferred from absent documents.
A conflicting current document requires further review.

Replacing the submission checklist invalidates current
applicability conclusions based on the earlier checklist.
Prior decisions and documents remain immutable.

The evaluator refreshes the browser workspace to see
the latest status, provenance and remaining requirements.

Readiness for final review requires:
- An open case.
- All six base requirements verified.
- Every conditional requirement resolved.
- No outstanding persisted health-evidence responsibility.
- An applicable referral-based packet deadline.

An overdue packet must remain visible and actionable.

Readiness is not submission authority, clinical approval,
distribution, acceptance or receipt.

The existing restricted offline independent-review boundary
remains in force.

Final evaluation-team review and authorized manual packet
transfer and receipt belong to the complete evaluation
workspace implementation in M5-R3.5.

AI remains OFF.

Assisted-by: ChatGPT (OpenAI)
