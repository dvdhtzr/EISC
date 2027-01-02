# Visit claims

The biller of a case opens one claim for each delivered therapy visit. This is the fourth of five parts of M26 in the
[design gap closure plan](DESIGN_GAP_CLOSURE_PLAN.md), and follows page 14 of the design. Approval, release and
submission come in part 5, so nothing here is approved or submitted yet. EISC sends nothing.

## Which visits

Only a delivered visit that the coordinator recorded from the provider's signed session note (part 2) can be
claimed. A parent's report of a visit supports monitoring and is never billable, so a claim for it is refused. A
withdrawn visit cannot be claimed; a visit withdrawn after its claim was opened holds that claim. Service coordination
is never a visit claim. A second claim for the same visit is refused. A claim opened by mistake is withdrawn with a
reason; it stays on record, and the visit can then be claimed again.

## What the claim is worth

The visit rate approved for the discipline and the way it was delivered, on the day of the visit. The rate modifier
adds its percentage when the child lived in a listed ZIP code that day, the discipline is listed and the visit was
delivered in a listed way (at home or in the community in the synthetic rules). A telehealth visit and coordination
never get it. A visit shorter than authorized is held, not paid less. The amount is worked out from the records each
time the page opens. Approval will fix it in part 5.

Each visit uses one unit of the service's authorization, in the order the claimed visits took place. A withdrawn claim
gives its unit back.

## What holds a claim

| Hold | Who acts |
| --- | --- |
| The visit was withdrawn after the claim was opened | The coordinator |
| The service has no authorization | The coordinator |
| The visit is outside the period of the authorization | The coordinator |
| The authorization has no unit left for this visit | The coordinator |
| The visit is shorter than the authorized minutes | The coordinator |
| The visit was delivered another way than the plan authorizes | The coordinator |
| The visit rate needs a caregiver log, and none is recorded | The coordinator |
| The child's insurance is not recorded for the day | The coordinator |
| The session note is not verified yet | A supervisor |
| The caregiver log is not verified yet | A supervisor |
| No visit rate is approved for the service on the day | A supervisor |
| The provider is not on the provider records for the day | An administrator |
| No billing entity, agreement or payer enrollment for the day | An administrator |

## Where

`/cases/<id>/claims`, below the evaluation claims, for the biller assigned to the billing of the case. Every claim
and withdrawal keeps its history, appears in the reviewer export, and can be read, not changed, once the case is
closed. A repeated save returns the page; the same claim with other details is refused.

## Upgrade

Apply migrations up to `20270129100000_VisitClaims`, then run `deploy/sql/provision-runtime-role.sql`.
`Update-EiscDatabase.ps1` does both. Rebuild the web app too.

Acceptance: `M26_VISIT_CLAIMS_PASS` (`--visit-claims-only`, also part of the native matrix) and the interactive
walkthrough.
