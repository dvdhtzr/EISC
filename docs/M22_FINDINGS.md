# Team and findings

`/cases/<case ID>/findings` is where a supervisor records what the verified evaluation documents show. It is
the second of four parts of M22 in the [design gap closure plan](DESIGN_GAP_CLOSURE_PLAN.md). Before, each
record needed an offline command. The documents are filed and verified in the
[evaluation packet](M22_EVALUATION_PACKET.md).

## Who can use it

| Person | Can do |
| --- | --- |
| An evaluator with **Evaluation** on the case | Read |
| A supervisor with **Evidence review** on the case | Read, and record from the documents that they verified |
| Either of them, also with **Consent** | The same for the family's choice, which is hidden without it |

Coordinators have no access. Supervisors arrive from **Document review** in their queue, which counts the
verified documents they still have to record from.

## What is recorded

| Part | From the document |
| --- | --- |
| Team: required disciplines, who covers each, and where the plan shows their qualification | Evaluation team plan |
| Languages, interpreter, specialist, and whether the evaluation can take place | Language and access plan |
| Whether the family wants the family assessment | Family assessment |
| The five domains | Evaluation report |
| The sources: family, observation, measurement, interpretation | Evaluation report |
| Conclusion: eligible, not eligible or not decided, and whether the report supports it | Evaluation report |

## Rules

- **Only the supervisor who verified the document** records from it, with the same account.
- **Members are real, assigned people.** Each member is an evaluator on this case with a verified identity,
  and every required discipline is covered. The supervisor cannot be a member, whichever account they use.
- **The team does not judge itself.** Nobody whose person belongs to the current team can record domains,
  sources or a conclusion. This holds for the offline commands too.
- **Final for one version.** Saving the same content again changes nothing. A change needs a new version of
  the document, which is verified and recorded again. Earlier records stay readable.
- **The team comes first.** Language and access, and the conclusion, belong to one team record. If a member
  loses access or the plan is replaced, the page says that the team no longer counts.
- **Domains and sources are saved together**, all or none. A measurement names its instrument and unit,
  unless it was not assessed.
- **A conclusion opens nothing.** It creates no service, plan or authorization. EISC draws no clinical
  conclusion; it keeps the one the team wrote.

## Records and security

The six tables of the offline commands hold the records: `evaluation_team_record`,
`evaluation_access_record`, `evaluation_family_choice`, `evaluation_domain_evidence`,
`evaluation_source_evidence` and `evaluation_team_conclusion`. All keep their history and are in the
reviewer export. `evaluation_team_conclusion.outcome` is new. It is empty for conclusions recorded with the
offline command, which does not ask for it.

The web application's database login can call only `eisc_finding_read` and `eisc_finding_record`. The
migration takes the rules from the offline functions, so both ways in share them.

## Upgrade

Apply migrations up to `20270110100000_EvaluationFindings`, then rerun
`deploy/sql/provision-runtime-role.sql`. `Update-EiscDatabase.ps1` does both. Rebuild the web app too.

Acceptance: `M22_FINDINGS_PASS` (`--findings-only`, also part of the native matrix) and one step of the
[browser walkthrough](M16_INTERACTIVE_ACCEPTANCE.md).
