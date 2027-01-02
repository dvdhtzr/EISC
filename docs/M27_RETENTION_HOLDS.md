# Retention and legal holds

Each case shows until when its records are kept, and a supervisor can hold them. This is the second part of M27 in
the [design gap closure plan](DESIGN_GAP_CLOSURE_PLAN.md), from page 17 of the design ("Records need a lifecycle";
10 NYCRR 69-4.26). Nothing is removed in this part: disposal comes in part 3, and a hold will block it.

## How long records are kept

| Records | Counted from | Without an approved value |
| --- | --- | --- |
| Case record | The last service day: a coordination contact, an evaluation visit that took place, or a delivered visit that was not withdrawn. With no service yet, the referral date | Six years |
| Billing records | The last billed service day: a coordination line or a claim | Six years |

The approved value **Record retention** gives the years for each (at least six, the New York minimum, and at most
100) and who keeps the records. It is proposed and approved on **Policy values** like the others. Counsel sets the
real periods; the test values are invented. While a case is open, each new service moves its dates later, so the page
says "at least".

## Legal holds

A supervisor with the reviewer export of the case places a hold with its reason, and lifts it with another reason.
One hold is in place at a time. A hold and its release are kept for good, write an audit event
(`legal_hold_placed`, `legal_hold_lifted`) and appear in the reviewer export.

## Where

- **Retention and holds** (`/cases/<id>/records`): linked from the coordinator's case page and from the inspection
  requests of the case. The coordinator and the supervisor see the dates and holds; only the supervisor places and
  lifts holds.
- **Policy values** (`/policy-values`): the **Record retention** value.

## Upgrade

Apply migrations up to `20270202100000_RetentionHolds`, then run `deploy/sql/provision-runtime-role.sql`.
`Update-EiscDatabase.ps1` does both. Rebuild the web app too.

Acceptance: `M27_RETENTION_HOLDS_PASS` (`--retention-holds-only`, also part of the native matrix), the policy value
unit tests and the interactive walkthrough.
