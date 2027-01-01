# Deposits

The fourth of five parts of M25, billing foundations, in the
[design gap closure plan](DESIGN_GAP_CLOSURE_PLAN.md). It follows page 14 of the design.

## Recording a deposit

A biller opens **Deposits** and records each bank deposit: the day it reached the bank, the amount, the payer route
(Medicaid or municipal escrow) and the bank reference. A bank reference is recorded once.

## Matching remittances

The biller then chooses **Match remittances** on the deposit and picks the remittances it holds. Only remittances
that a supervisor confirmed, on the deposit's route and on the biller's own cases, are offered. A remittance belongs
to one deposit at most, and a deposit can take more remittances until it is matched.

A deposit is **matched** only when its remittances add up to its amount. Otherwise it stays open as **unmatched**,
with the difference, for someone to investigate. For example, a deposit of $33.18 that holds a $38.18 remittance is
unmatched, $5.00 below its remittances.

## The money of a line

The line page shows what the line was expected to bring (the submitted amount), what the payer allowed, what it paid
after any money taken back, what is still outstanding, the supervisor's decision on a difference, and the deposit that
holds each remittance. The allowed amount is known when the supervisor entered it while confirming the remittance. It
is optional and never less than what was paid.

EISC moves no money and records no payroll.

## Records and security

Deposits are in `billing_deposit`, and each remittance in a deposit is a row of `billing_deposit_match`. Both keep
their history and are closed to the web application's database login, which can call `eisc_billing_deposit_list`,
`eisc_billing_deposit_record` and `eisc_billing_line_deposits`. Only a biller records them, and each deposit and each
match writes an audit event. A repeated save is stored once. The reviewer export of a case holds the deposits that
hold its remittances.

## Upgrade

Apply migrations up to `20270125100000_Deposits`, then rerun `deploy/sql/provision-runtime-role.sql`.
`Update-EiscDatabase.ps1` does both. Rebuild the web app too.

Acceptance: `M25_DEPOSITS_PASS` (`--deposits-only`, also part of the native matrix) and one step of the
[browser walkthrough](M16_INTERACTIVE_ACCEPTANCE.md).
