# The evaluation packet

`/cases/<case ID>/packet` is where an evaluator or the coordinator files the documents of an
evaluation and a supervisor decides on them. It is the first of four parts of M22 in the
[design gap closure plan](DESIGN_GAP_CLOSURE_PLAN.md). Before, each step needed an offline command.

## Who can use it

| Person | Can do |
| --- | --- |
| An evaluator with **Evaluation** on the case, or its assigned coordinator | Read, file, replace |
| A supervisor with **Evidence review** on the case | Read, open, verify, reject, decide which documents are needed |
| Any of them, also with **Consent** | The same for the four consent documents, which are hidden without it |

An administrator grants all three on [Case assignments](M5_CASE_ACCESS_ADMINISTRATION.md). **Consent** can
now be granted to an evaluator too. Evaluators reach the page from the evaluation, coordinators from the
case, and supervisors from **Document review** in their queue. The evaluation itself stays closed to coordinators.

Whoever filed a document cannot decide on it, whichever account they use. This now holds for every
document of the packet and for the offline commands too. Before, a second account was stopped only for the
pathway, team and access plans.

## The documents

- **Every packet:** submission checklist, signed evaluation consent, EI-Hub summary, health assessment,
  report and summary.
- **Only when it applies:** telehealth consent, reason for a delay, outside evaluation, family assessment.
- **Team and language:** the team plan and the language and access plan.
- **Screening or a diagnosed condition:** other ways to evaluate, which hold the full evaluation packet.

The consent documents are the evaluation, telehealth and screening consents and the family assessment.

## Rules

- **Open first.** A supervisor opens the original before deciding. EISC checks the stored file and records
  the opening. A changed file is not served.
- **One decision for each version.** It is final. A correction is a new version, which can be filed after the
  decision and needs its own review. The earlier version and its decision stay in the history.
- **The checklist decides what is needed.** A supervisor decides for each conditional document whether it
  is needed, after opening the verified checklist. When the checklist is replaced, they decide again.
- **A decision needs a current supervisor.** If the supervisor loses the assignment, what they verified
  shows **No longer counts**, until it is granted again or a new version is verified.
- **A rejected document holds nothing.** A screening plan that was filed by mistake holds the packet only
  until a supervisor rejects it. The same holds for a conditional document that is not needed.
- **Saved once.** A repeated upload after a lost answer is one document.
- EISC sends nothing, decides nothing about the child, and opens no service or authorization.

## Limits

- A file can be stored once in the agency. A file that was already filed on the
  [Documents](M19_DOCUMENTS.md) page, or on another case, is refused here.
- A health assessment that was verified on the [Evidence](M19_EVIDENCE.md) page counts, and cannot be
  filed here again.
- What a verified document shows is recorded on the [Team and findings](M22_FINDINGS.md) page.

## Records and security

`mde_packet_intake`, `mde_packet_review` and `mde_packet_applicability` are the records of the offline
commands. `mde_packet_opening` is new and in the reviewer export. All keep their history and are closed to
the web application's database login, except for reading the first three. Five functions check the person,
the assignment and the case: `eisc_packet_read`, `_file`, `_open`, `_decide` and `_require`. The migration
takes the rules from the offline functions, so both ways in share them.

## Upgrade

Apply migrations up to `20270110090000_CoordinatorPacket`, then rerun `deploy/sql/provision-runtime-role.sql`.
`Update-EiscDatabase.ps1` does both. Rebuild the web app too.

Acceptance: `M22_PACKET_PASS` (`--packet-entry-only`, also part of the native matrix) and one step of the
[browser walkthrough](M16_INTERACTIVE_ACCEPTANCE.md).
