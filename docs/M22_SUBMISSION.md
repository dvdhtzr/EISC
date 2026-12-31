# Submission and delivery

`/cases/<case ID>/submission` records what happened to each version of the evaluation report after it was
verified: the four events of its submission, and its delivery to the parent. It is the last of four parts of
M22 in the [design gap closure plan](DESIGN_GAP_CLOSURE_PLAN.md). With it, a packet goes from assignment to
distribution without an offline command.

EISC sends nothing. Staff submit and deliver in the official systems and record here what they did.

## Who can use it

| Person | Can do |
| --- | --- |
| An evaluator with **Evaluation** on the case, or its assigned coordinator | Read and record |
| A supervisor with **Evidence review** on the case | Read |

Evaluators arrive from the evaluation and the packet, coordinators from the case.

## Four events of one version

| Event | Can follow | Needs |
| --- | --- | --- |
| Submitted | Nothing yet | The newest version, verified, with the team's conclusion for this version |
| Returned for changes | Submitted | What has to change. The version goes no further; a new version is submitted |
| Accepted | Submitted, not returned | |
| Distributed | Accepted | |

Each event has a date, which is not in the future or before the version was filed, and a reference such as
a confirmation or letter number. Each is recorded once and is final.

## Delivery to the parent

Every verified version is delivered on its own: when, how (mail, email, in person or a portal), to whom,
and then when the parent received it. A version stays **open** until its receipt is recorded. A receipt
for version 1 does not close the delivery of version 2 (guide case EI-05). The page counts the open
versions.

Nothing here opens a service, a plan or an authorization.

## Records and security

`evaluation_submission_event` and `evaluation_report_delivery` are new. Both keep their history, are closed
to the web application's database login and are in the reviewer export. Each save writes an audit event.
The web application can call only `eisc_submission_read`, `_record_event` and `_record_delivery`. A
repeated save after a lost answer is one record. The older offline receipt (`evaluation_packet_receipt`)
keeps working and is still shown on the evaluation page.

## Upgrade

Apply migrations up to `20270112100000_EvaluationSubmission`, then rerun
`deploy/sql/provision-runtime-role.sql`. `Update-EiscDatabase.ps1` does both. Rebuild the web app too.

Acceptance: `M22_SUBMISSION_PASS` (`--submission-only`, also part of the native matrix) and one step of the
[browser walkthrough](M16_INTERACTIVE_ACCEPTANCE.md).
