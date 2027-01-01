# Closing facts and the official exit

The closing page (`/cases/<case ID>/closing`) records the facts of closing a case under **Close the case**. It is
part 4 of M24 in the [design gap closure plan](DESIGN_GAP_CLOSURE_PLAN.md), for acceptance tests 4 and 5 and guide
cases EI-19 and EI-20. Who can record them is the same as for [the notice and objection](M24_TRANSITION_NOTICE.md).
EISC records what people did. It sends nothing to the state.

## The facts

| Fact | Records |
| --- | --- |
| Closing reason | The reason, the requested exit date, and who gave the reason |
| Closure form signed | Who signed |
| Closure form sent | How it was sent and its reference |
| Official exit in the state record | Where it is shown and the state record's reference |

Reasons: moved to preschool special education, reached age three, the family withdrew, the family moved away, found
not eligible, the family could not be reached. The newest reason counts.

## Rules

- Signing and sending the closure form set no exit date. A withdrawal signed on one day and sent the next shows no
  official exit (EI-19).
- The form is sent only after it is signed, except when the child was found not eligible.
- When the team's newest conclusion found the child not eligible, the reason must be ineligibility, and that reason
  needs such a conclusion. No signature is asked for, so silence is never a signature (EI-20).
- The official exit needs a closing reason first.
- **Close the case** now also waits for a closing reason, a signed form when the family withdrew, and the official exit.
  The server checks this on the close itself.

## When EI ends

The page shows when EI ends. It is the day before the third birthday, unless the newest committee (CPSE) decision found
the child eligible before that birthday and the family's newest choice is to stay in EI. Then it is August 31 for a third
birthday from January to August, and December 31 for one from September to December. Both come from the steps of
[part 2](M24_TRANSITION_STEPS.md).

## Records and security

`case_closing_fact` keeps its history, is closed to the web application's database login and is in the reviewer export.
Each save writes an audit event. The web application can call only `eisc_closing_fact` and `eisc_closing_gate`, in
addition to the functions of the earlier parts. The offline `transition_closure_evidence` table and its guard are unchanged.

## Upgrade

Apply migrations up to `20270121100000_ClosingFacts`, then rerun `deploy/sql/provision-runtime-role.sql`.
`Update-EiscDatabase.ps1` does both. Rebuild the web app too. An open case that is ready to close needs its closing
facts recorded before it can be closed.

Acceptance: `M24_CLOSING_FACTS_PASS` (`--closing-facts-only`, also part of the native matrix) and one step of the
[browser walkthrough](M16_INTERACTIVE_ACCEPTANCE.md).
