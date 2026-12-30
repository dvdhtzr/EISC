# R3.4C2B2 — Independent offline intake reviewer

Since M19 a signed-in supervisor can do the same in the browser, on the
[Evidence page](M19_EVIDENCE.md), under the same rules.

Run the existing trusted offline EI.Ingest operator with the command `intake-milestone-review`. A dedicated current supervisor login, explicit case document-review assignment, current intake task and exact current report are required before protected original inspection. The operator verifies or rejects an original PDF/image, with an explicit finding and expected review version; no document is transmitted externally. The database binds the decision, source, actor and target in an immutable receipt. Rejected evidence cannot itself be reused for verification. A later affirmative review needs distinct supporting evidence and the current review version. Once verified, the current report cannot receive a second independent registration through this command. Source correction and post-closure reconciliation require their own workflow.

Only an affirmative review registers the exact original as case stage evidence, independently checked by the existing closure guard. The review command never closes a task, changes an original deadline, grants consent or changes an assignment. Coordinator closure remains separate. The existing privileged historical stage-evidence registrations are retained without implying production approval.
