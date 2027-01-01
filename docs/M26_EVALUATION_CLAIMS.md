# Evaluation claims

The biller of a case opens one claim for each evaluation, however many visits it took. This is the third of five
parts of M26 in the [design gap closure plan](DESIGN_GAP_CLOSURE_PLAN.md), and follows page 14 of the design.
Visit claims are in [part 4](M26_VISIT_CLAIMS.md). Approval, release and submission of these claims come in part 5, so nothing here is
approved or submitted yet. EISC sends nothing.

## Which evaluations

- **The core evaluation** of the case. Every completed visit counts toward its one claim. Its evaluators are those of
  the completed visits, and the day of service is the day of the last completed visit.
- **A supplemental evaluation** with its own authorization. It is claimed on its own once it is done. The biller
  names the evaluator who did it. The day of service is the day it was done.

An evaluation that is not completed cannot be claimed. A second claim for the same evaluation is refused. A claim
opened by mistake is withdrawn with a reason; it stays on record, and the evaluation can then be claimed again.

## What the claim is worth

The claim is paid at the evaluation rate approved for the day of service, once, whatever the number of visits or
minutes. Testing time never goes through the coordination calculator. The rate modifier adds its percentage when the
child lived in a listed ZIP code on the day of service and every completed visit was in person, at home, in the
community or at a facility, as the modifier lists. One telehealth visit removes it. A supplemental evaluation
records no place, so the modifier does not apply to it.

The amount is worked out from the records each time the page opens. Approval will fix it in part 5.

## What holds a claim

| Hold | Who acts |
| --- | --- |
| The evaluation report is not accepted yet | The coordinator |
| A visit of the evaluation has no outcome yet | The coordinator |
| The authorization of a supplemental evaluation is not approved | The coordinator |
| The child's insurance is not recorded for the day | The coordinator |
| No evaluation rate is approved for the day | A supervisor |
| An evaluator is not enrolled to render services on the day | An administrator |
| No billing entity, agreement or payer enrollment for the day | An administrator |

## Where

`/cases/<id>/claims`, for the biller assigned to the billing of the case. The billing queue links each line to the
claims of its case. Every claim and withdrawal keeps its history, appears in the reviewer export, and can be read,
not changed, once the case is closed. A repeated save returns the page; the same claim with other details is refused.

## Upgrade

Apply migrations up to `20270128100000_EvaluationClaims`, then run `deploy/sql/provision-runtime-role.sql`.
`Update-EiscDatabase.ps1` does both. Rebuild the web app too.

Acceptance: `M26_EVALUATION_CLAIMS_PASS` (`--evaluation-claims-only`, also part of the native matrix) and the
interactive walkthrough.
