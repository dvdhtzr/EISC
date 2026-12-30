# Coordinator workflow

A coordinator can work DEMO-001 from the queue to its closed tasks using only
persisted data. Most of this existed before M12. This page describes what M12
changed.

## Next actions

- A contact can create a next action with a deadline. Staffing calls now can
  too, not only family contacts, voicemails and unanswered calls.
- The queue and the case show what was agreed, such as "Call the agency about
  the first visit", instead of only "Coordinator follow-up".
- Correcting a contact no longer blocks its follow-up. Before M12 the task could
  never be closed once its contact was corrected. It closes while the current
  version of the contact still states the same commitment.
- After saving completion evidence, the case returns to the same task so that it
  can be closed.

## Missing health evidence

The case warns when no supervisor has verified signed health evidence. If no
follow-up exists, the assigned coordinator can choose **Assign follow-up to me**.
The deadline is the evaluation packet deadline. Without one clear packet policy
the button is not offered.

The task closes only with evidence that a supervisor verified on the
[Evidence page](M19_EVIDENCE.md) or through the
[offline review](M5_STAGE_EVIDENCE_REVIEW_OPERATOR.md). The same applies to a
first visit.

## Refused saves

The service now says why it refused a save, for example that a note was already
corrected in another window, that a task is already closed, or that a supervisor
has not verified the evidence. Nothing is stored in these cases. The reason is
shown until the coordinator acknowledges it. After a page reload only the general
message remains, because the recovery record keeps the status, not the reason.

Reasons are given only after access to the case was checked.

## Limits

- No screen creates a first-visit task. DEMO-001 has one from its seed.
- In Demo Mode both reviewed documents are already seeded, so the missing
  health evidence warning does not appear there.

## Upgrade

No migration and no new database permission.

Acceptance: `M12_MISSING_HEALTH_EVIDENCE_PASS` and `M12_COORDINATOR_SLICE_PASS`.
Both run with `--demo-mode-only` and in the native matrix. They cover repeated
requests, stale and invalid saves, and the audit chain.
