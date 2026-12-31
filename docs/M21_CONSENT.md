# Consent for each service

`/cases/<case ID>/consents` shows what the family allowed, refused or withdrew. The coordinator records
it, and a supervisor approves a signed consent. It is the second of four parts of M21 in the
[design gap closure plan](DESIGN_GAP_CLOSURE_PLAN.md). Before, a consent needed an offline command.

## Three answers

| Answer | What is needed | When it counts |
| --- | --- | --- |
| Signed consent | A verified consent form, and the approval of a supervisor | After the approval |
| Refusal, for example of video visits | The day, who said it and how | At once |
| Withdrawal of a consent | The day, who said it and how | At once |

A refusal and a withdrawal only limit what the agency may do, so they wait for nobody.

A consent covers one service and one purpose. It names the person who signed, the recipients, the
details they may receive and how these may be shared. The page offers four purposes: starting the
service, sharing information to find a provider, video visits, and the transition to preschool
services. Another purpose appears when a supervisor has recorded
[who may decide](M19_DECISION_MAKERS.md) for it.

## Who can use it

| Person | Can do |
| --- | --- |
| The coordinator of the case, with **Consent** | Read, enter, refuse, withdraw |
| A supervisor with **Evidence review** and **Consent** on the case | Read, approve, reject |

An administrator grants **Consent** on [Case assignments](M5_CASE_ACCESS_ADMINISTRATION.md). It was
called Consent evidence and could be given only to supervisors. Whoever entered a consent cannot
approve it, whichever account they use. The person who signed cannot enter or approve it either.

## Rules

- **Authority comes first.** The person must be verified as decision-maker for that service and
  purpose on the day of the signature. EISC checks it when the consent is entered and again when it is
  approved. If the authority ends later, the consent shows **Do not use: needs review**.
- **An old form does not come back.** A form signed before a later refusal or withdrawal is refused.
  This holds for a form that was already waiting too. A new signature is a new answer.
- **A refusal cannot hide a consent.** While a consent for the same service and purpose counts, the
  coordinator withdraws that one.
- One consent for each service and purpose can wait at a time. Several can count, for example for
  different recipients.
- Transferring a packet to the preschool committee still needs a consent for that purpose, in writing,
  for the committee, that covers the transition summary.

EISC does not yet stop staff from planning video visits after a refusal. The refusal is shown, and part
4 of M21 puts it in front of the coordinator before a call.

## A first authorization that arrives after the plan

On the [Family plan](M21_FAMILY_PLAN.md) page the coordinator chooses **Add an authorization** for a
service that has none. The document is filed as a **Service authorization**, verified by a supervisor and
then compared by one with what was entered. The approval makes the service ready for staffing. It
records no visit and closes no task. A change to an existing authorization works as before.

## Records and security

- `consent_entry` holds every answer, and `consent_entry_review` the decisions. `authorization_entry` and
  `authorization_entry_review` do the same for authorizations. None can be changed or emptied, the web
  service cannot read or write them directly, and all are in the reviewer export.
- An approval writes `consent`, `case_document_evidence` and `case_document_receipt`, the records that the
  offline command and the coordinator create together. A withdrawal adds a new version of the consent.

## Limits

- A closed case accepts no new answer.
- EISC records the signed form. It does not collect signatures.
- A withdrawal opens no task. That is milestone M23.

## Upgrade

Apply migrations up to `20270106100000_ConsentEntry`, then rerun `deploy/sql/provision-runtime-role.sql`.
`Update-EiscDatabase.ps1` does both. Rebuild the web app too.

Acceptance: `M21_CONSENT_PASS` (`--consent-only`, also part of the native matrix) and two steps of the
[browser walkthrough](M16_INTERACTIVE_ACCEPTANCE.md).
