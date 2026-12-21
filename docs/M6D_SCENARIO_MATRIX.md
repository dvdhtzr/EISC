# M6-D Deterministic Scenario Matrix

This matrix maps the existing synthetic acceptance scenarios to the
jurisdiction policy vocabulary. It is intentionally model-independent.

| Scenario | Workflow | Policy identifiers | Expected deterministic result |
|---|---|---|---|
| T01 | Referral clock | `intake.referral.day45` | Deadline remains bound to referral date |
| T02 | First visit / service independence | `intake.referral.day45` | First-visit task remains open independently |
| T03 | Evaluation packet | `evaluation.eligibility.evidence` | Missing signed/verified evidence blocks packet |
| T04 | Service billing | `billing.service.eligibility`, `billing.revenue.calculation` | Counted minutes and units are reproducible |
| T05 | Billing hold | `billing.service.eligibility` | Unverified interval holds the billing day |
| T06 | Paid correction | `billing.revenue.calculation` | Original payment remains immutable; correction is linked |
| T07 | Transition notification | `transition.readiness` | Verified written opt-out blocks notification |
| T08 | AI boundary | none | AI remains disabled; zero model calls |
| T09 | Retransmission | workflow idempotency + billing tools | One event and one posting survive retransmission |
| T10 | Authorization change | `service.authorization.change` | Parent signature alone does not alter authorization |
| R4 | DEMO-001 walkthrough | all applicable identifiers | Human-facing workflow agrees with deterministic results |

## Requalification rule

Each scenario must record the selected jurisdiction, policy-pack version,
source bundle ID, rule identifier(s), inputs, result, and blocking reason (if
any). A scenario is not qualified by a generic success response alone.
