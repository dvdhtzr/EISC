# Independent stage evidence review

Since M19 a signed-in supervisor can do the same in the browser, on the
[Evidence page](M19_EVIDENCE.md), under the same rules.

Task and case closure already require evidence that a supervisor other than the
coordinator has checked. The offline EI.Ingest command `stage-evidence-review`
registers that evidence from the original document.

| Classification | Lets the assigned coordinator |
| --- | --- |
| `verified_first_visit` | close the `confirm_first_visit` task for one service |
| `signed_health_evidence` | close the `obtain_signed_health_evidence` task |
| `written_opt_out` | close without a CPSE notification; it also blocks notification |
| `verified_cpse_notification` | record the notification |
| `verified_ei_closure` | close the case |

## Who can use it

The command needs the dedicated reviewer login already used by
`intake-milestone-review`: a current supervisor account, bound to that login,
with a current `documents_review` assignment on the case. The reviewer cannot be
the case's coordinator, the same person as the coordinator, or hold a
coordinator assignment on the case. The web application cannot run it or write
this evidence.

## What it records

The reviewer inspects a protected copy of the original PDF or image, then
verifies or rejects it with a finding and the actual occurrence time. A first
visit needs its start and end. Verification stores the original, one case event,
the stage evidence and an immutable review receipt in one transaction. The
finding is shown in the case history. The event and the evidence share the ID
`stage-review-<request ID>`.

- A rejected original cannot later verify the same claim.
- Evidence registered by mistake can be replaced until the coordinator uses it.
  The earlier event stays in the history. Used evidence and opt-outs cannot be
  replaced.
- A case can have only one signed health source, however it was registered.
- A closed case accepts no new evidence.

## What it does not do

It closes nothing. The coordinator closes tasks on the case screen, and records
the notification and closure on the [closing screen](M5_CASE_CLOSING_SCREEN.md).
Closure still requires a
transition plan, a recorded notification or verified opt-out, no open tasks, and
no R3.7 readiness holds.

Verified packet transfers, prior visits and change requests still have no
registration command. They are not required to close a case.

Acceptance: `VerifyM5StageEvidenceReviewAsync`, marker
`M5_ADMITTED_CASE_CLOSED_END_TO_END_PASS`.
