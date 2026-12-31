# Family record

`/cases/<case>/family` holds what EISC knows about the child and the family: the name, the address,
the caregivers and the language. It covers the second and third of four parts of M20 in the
[design gap closure plan](DESIGN_GAP_CLOSURE_PLAN.md), after [referrals](M20_REFERRALS.md).

## Address, caregivers and language

The coordinator of the case records these alone. No document or approval is needed. Each entry says
since when it is true and who told you. A supervisor of the case can read them.

| Choice | Use it when | What happens |
| --- | --- | --- |
| **Record a change** | The family moved, or a phone number changed | A new entry. The earlier one stays in the history |
| **Correct a mistake** | The entry was wrong from the start | The corrected entry counts instead. The wrong one stays in the history, marked as replaced |
| **End the role** | Somebody is no longer a caregiver | The person leaves the list and stays in the history |

The [assignment check](M20_ASSIGNMENT_CHECK.md), insurance and notices are on this page too.

An entry cannot start in the future, or before an earlier entry about the same subject. When
somebody else changed the entry in the meantime, the save is refused, so nothing is overwritten.

### A new address and the signed plan

EISC compares the address on the day the latest plan was signed with the current one. If they
differ, this page and the case page say so. The signed plan, its services and authorizations stay as
they are. The notice ends when a plan is signed after the move, or when the family moves back.

The notice asks for a decision by people: do the services still take place where the plan says?

### Caregivers have no authority to sign

A caregiver is somebody to call. Who may sign for the child is a separate record that a supervisor
[records from a verified document](M19_DECISION_MAKERS.md). Adding, changing or ending a caregiver changes nothing
there, and does not create a person who can sign.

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
- `family_record` holds the entries about the address, caregivers and language. It cannot be changed
  or emptied either.
- Access is the same as for the documents of the case.
- The reviewer export holds the tables as `name_correction`, `name_correction_review` and
  `family_record`.

## Limits

- Only the name of the child can be corrected, not the birth date or the EI number.
- Addresses are compared as text, without regard to capital letters. "Street" and "St" count as
  different. Correct the entry if the notice is wrong.
- The language and interpreter here do not fill in the evaluation plan, which records its own.
- A case must be open. For a child who returns under a new name after the case was closed, the
  referral stays on hold.

## Upgrade

Apply migrations up to `20270103100000_FamilyRecord`, then rerun
`deploy/sql/provision-runtime-role.sql`. `Update-EiscDatabase.ps1` does both. Rebuild the web app
too.

Acceptance: `M20_NAMES_PASS` (`--names-only`) and `M20_FAMILY_PASS` (`--family-only`), both also part
of the native matrix, and two steps of the [browser walkthrough](M16_INTERACTIVE_ACCEPTANCE.md).
