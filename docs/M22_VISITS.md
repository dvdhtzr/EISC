# Visits and reports

`/cases/<case ID>/visits` keeps the visits of an evaluation apart by what happened to them, and compares what
the reports of the evaluation say. It is the third of four parts of M22 in the
[design gap closure plan](DESIGN_GAP_CLOSURE_PLAN.md). Before, EISC had no record of evaluation visits.

## Who can use it

| Person | Can do |
| --- | --- |
| An evaluator with **Evaluation** on the case | Plan and cancel visits, record that their own visit took place, type in report details |
| The assigned coordinator | Plan and cancel visits. The reports stay hidden |
| A supervisor with **Evidence review** on the case | Read visits, report details and disagreements |

Evaluators and supervisors arrive from the evaluation and the packet, coordinators from the case.

## Visits

| State | Meaning |
| --- | --- |
| Planned | It has not begun yet |
| Completed | The visiting evaluator recorded that it took place, after it began |
| Cancelled | Someone recorded who cancelled it and why: the family, the agency or the evaluator |
| Uncertain | It began, and nobody recorded what happened |

An uncertain visit counts neither as completed nor as cancelled. Two cancelled visits and one uncertain
visit are two cancellations (guide case EI-03). An outcome is final. A visit that moves is cancelled and
planned again. A visit can be entered late, from the referral date on, and at most a year ahead.

## Report details

An evaluator types in from each report: the child's name, birth date, date of the evaluation, stated age,
and for each result its domain, instrument and unit. AI is off, so EISC reads nothing from the file. The
details belong to one version of the report and are final. A correction is a new version, filed in the
[evaluation packet](M22_EVALUATION_PACKET.md).

Reports are the evaluation report and summary, the outside evaluation, the EI-Hub summary and the screening
report. A replaced or rejected version is not compared.

## Disagreements

EISC raises one flag for each detail on which the current reports disagree, and lists every report with its
value. It corrects none of them.

| Flag | Compared |
| --- | --- |
| Name of the child | All reports, ignoring case and spacing |
| Birth date | All reports |
| Date of the evaluation | The evaluation report and its summary only. Other reports may come from another day |
| Age | The stated age with the report's own birth date and evaluation date |
| Instruments | The instruments named for each domain |
| Unit of a result | The unit of the same instrument in the same domain |

## Records and security

`evaluation_visit`, `evaluation_visit_outcome` and `evaluation_report_detail` are new. All keep their
history, are closed to the web application's database login and are in the reviewer export. Each save
writes an audit event. The web application can call only `eisc_visit_read`, `_plan`, `_record_outcome` and
`_record_details`. A repeated save after a lost answer is one record.

## Upgrade

Apply migrations up to `20270111100000_EvaluationVisits`, then rerun `deploy/sql/provision-runtime-role.sql`.
`Update-EiscDatabase.ps1` does both. Rebuild the web app too.

Acceptance: `M22_VISITS_PASS` (`--visits-only`, also part of the native matrix) and one step of the
[browser walkthrough](M16_INTERACTIVE_ACCEPTANCE.md).
