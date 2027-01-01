# Case closing screen

`/cases/{caseId}/closing` lets the assigned coordinator finish a case in three
steps. It opens from "Closing this case" in the case workspace.

1. Record the transition plan. The screen shows the calculated dates first.
2. Record the school district (CPSE) notification, unless the family opted out or objected in writing. It needs
   a notice given to the parent 30 full days earlier, recorded on the
   [transition page](M24_TRANSITION_NOTICE.md).
3. Close the case.

Steps 2 and 3 each use one piece of evidence that a supervisor already verified
on the [Evidence page](M19_EVIDENCE.md) or with the
[offline review command](M5_STAGE_EVIDENCE_REVIEW_OPERATOR.md). The
screen lists only evidence that the closing rules would accept. When a step is
not available, it says why, and lists the open tasks and any missing transition
records.

## Rules

The screen adds no authority. The existing completion rules decide every write
again on the server, so a stale page cannot close a case.

- Reading and writing need a current coordinator assignment with the
  `transition` scope. Writing also needs to be the case's assigned coordinator.
- Reads are audited as `read_case_closing`.
- The browser accepts only the plan, notification and closure steps, each with
  its exact input. An interrupted submission is kept and retried through the
  ordinary recovery panel.
- A closed case cannot be reopened here.

Requests: `GET /api/workspace/cases/{id}/closing` and
`POST /api/workspace/cases/{id}/closing/{plan|notification|closure}`.

## Limits

An administrator grants the `transition` assignment on the
[case assignments page](M5_CASE_ACCESS_ADMINISTRATION.md). In Demo Mode the coordinator has it, the family has opted out,
and no approval to close is seeded, so DEMO-001 stays open.

Acceptance: `M5_CASE_CLOSING_BROWSER_PASS` (`--demo-mode-only`) closes DEMO-001
through the browser requests. `M5_ADMITTED_CASE_CLOSED_END_TO_END_PASS`
(`--referral-clock-only`) checks that the screen agrees with each completion.

Since M24 part 4, closing the case also needs the closing reason, a signed closure form when the family withdrew, and
the official exit from the state record. They are recorded under Close the case ([details](M24_CLOSING_FACTS.md)).
