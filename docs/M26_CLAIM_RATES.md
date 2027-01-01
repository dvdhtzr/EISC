# Evaluation and visit rates

Three new policy values hold what an evaluation or a therapy visit is paid, and when the rate modifier adds to it.
This is the first of five parts of M26 in the [design gap closure plan](DESIGN_GAP_CLOSURE_PLAN.md), and follows
page 12 of the design. No claim uses them yet. Evaluation and visit claims come in the next parts.

They are proposed and approved on `/policy-values` like the other values: one person proposes, another supervisor
approves, and a new version never changes an earlier one. See [policy values](M19_POLICY_VALUES.md).

| Value | What it holds |
| --- | --- |
| Evaluation rates | One amount for a core evaluation and one for a supplemental evaluation, however many visits it took |
| Visit rates | An amount for each visit, by service and way of delivery, and whether a caregiver log is needed |
| Rate modifier by ZIP code | The percentage, the child's residential ZIP codes, the activities and the in-person deliveries it covers |

## Rules EISC checks

- Amounts are in dollars and cents, above zero.
- Each service and way of delivery has one visit rate.
- The modifier is above 0% and at most 25%. ZIP codes have five digits and appear once.
- The modifier never covers service coordination or telehealth. A value that lists either is refused.
- The modifier applies when the activity and the delivery are listed and the child lived in a listed ZIP code.
  The amount goes up by the percentage and is rounded to the cent, so $83.78 at 4% is $87.13.

The invented values in the tests follow the design's New York City examples: $517.52 for a core evaluation and
$83.78 for a speech visit at home. They are not authoritative.

## Upgrade

Apply migrations up to `20270126100000_ClaimRates`. `Update-EiscDatabase.ps1` does this. Rebuild the web app too.

Acceptance: `M26_CLAIM_RATES_PASS` (`--claim-rates-only`, also part of the native matrix) and the unit tests in
`M26ClaimRateRuleTests`.
