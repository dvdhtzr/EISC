# Payer outcomes

The third of five parts of M25, billing foundations, in the
[design gap closure plan](DESIGN_GAP_CLOSURE_PLAN.md). It follows page 14 of the design.

## The payer's decisions

Once the payer has received a delivery, the biller records the payer's decision under **Payer decisions** on the
line page:

| Decision | What the biller also records |
| --- | --- |
| Rejected, Denied, Partly paid | The payer's reason codes and wording, exactly as received, who must supply what is missing (the coordinator, the supervisor or the biller), and what is missing |
| Accepted, Paid | Reason codes only if the payer gave any |

Each decision has the date and the reference of the payer's notice. Decisions belong to the latest delivery that
the payer received. A delivery the payer never received is recorded under **Record delivery** as before.

Money still comes only from a remittance that a supervisor confirmed. A decision of **Paid** or **Partly paid**
records what the payer said, not an amount.

## Correction before a new delivery

After a rejection or a denial, nothing else is recorded for that delivery and the claim is not delivered again
until the biller records the correction: what was corrected, when, and its reference. After the correction,
**Record delivery** offers a new delivery, and the payer's decisions on it follow.

## Medicaid denial and municipal escrow

A Medicaid denial moves the day to municipal escrow only through a route review. A supervisor with the billing
review of the case chooses **Review the route** on the billing review page, with the document they checked and the
reason. The review names the denial. From then on the route of that service day is municipal escrow, and the
enrollment for municipal escrow applies. What was submitted keeps the route it was submitted with.

## Records and security

Decisions and corrections are in `billing_payer_outcome`, which keeps its history and is closed to the web
application's database login. The web application can call `eisc_billing_line_outcomes` and
`eisc_billing_payer_outcome_record`. Only the biller assigned to the case records them, and each one writes an audit
event. A repeated save is stored once. Route reviews are billing review evidence (`revenue_evidence` of kind
`route_review`). The reviewer export of a case holds both.

## Upgrade

Apply migrations up to `20270124100000_PayerOutcomes`, then rerun `deploy/sql/provision-runtime-role.sql`.
`Update-EiscDatabase.ps1` does both. Rebuild the web app too. Nothing changes for lines already delivered until a
decision is recorded.

Acceptance: `M25_PAYER_OUTCOMES_PASS` (`--payer-outcomes-only`, also part of the native matrix) and one step of the
[browser walkthrough](M16_INTERACTIVE_ACCEPTANCE.md).
