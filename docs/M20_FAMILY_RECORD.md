# Family record

`/cases/<case>/family` holds what EISC knows about the child and the family. It is the second of
four parts of M20 in the [design gap closure plan](DESIGN_GAP_CLOSURE_PLAN.md), after
[referrals](M20_REFERRALS.md). For now it covers the child's name. Address, caregivers and language
follow in the third part.

## Correct a name

1. The coordinator of the case files the document that shows the name, and a supervisor verifies it
   under [Documents](M19_DOCUMENTS.md).
2. The coordinator chooses **Correct the name**, types the name as the document shows it, selects
   the document and says why the name changes. Nothing changes yet.
3. A supervisor opens the document and approves or rejects. The supervision queue shows how many
   corrections wait. The coordinator cannot approve, not even with a second account.

An approval does two things together, or neither:

- It changes the name of the one child record. Every page, new contact note and new export shows
  the new name.
- It opens a request for the change form that tells the city. The form is listed under Documents
  as "Not sent yet". It stays open until somebody sends it, it comes back and a supervisor verifies
  it. EISC does not send it.

Only one correction can wait at a time. A rejected one changes nothing.

## Where the old name remains

- In the history on this page and in the reviewer export.
- In contact notes that were recorded before the correction, because they show what was written
  then.
- In the original documents.

A referral that arrives under the old name still finds the child, so it does not create a second one.

## Refused corrections

| Situation | What happens |
| --- | --- |
| The document is not verified, or was rejected since | Verify it first |
| Another child has the new name and the same birth date | Refused, unless both have known and different EI numbers |
| The case is closed | The record can be read and not changed |

## Records and security

- `child_name_correction` holds each proposal and `child_name_correction_review` each decision. They
  cannot be changed or emptied, and the web service cannot read or write them directly.
- The web service still cannot change a person record. Only the approval function does.
- Access is the same as for the documents of the case.
- The reviewer export holds both tables as `name_correction` and `name_correction_review`.

## Limits

- Only the name of the child can be corrected, not the birth date or the EI number.
- A case must be open. For a child who returns under a new name after the case was closed, the
  referral stays on hold.

## Upgrade

Apply migrations up to `20270102100000_NameCorrections`, then rerun
`deploy/sql/provision-runtime-role.sql`. `Update-EiscDatabase.ps1` does both. Rebuild the web app
too.

Acceptance: `M20_NAMES_PASS` (`--names-only`, also part of the native matrix) and one step of the
[browser walkthrough](M16_INTERACTIVE_ACCEPTANCE.md).
