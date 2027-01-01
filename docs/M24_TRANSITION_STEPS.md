# From the conference to the preschool start

The transition page (`/cases/<case ID>/transition`) records each step from the conference to the preschool start
as its own fact. It is part 2 of M24 in the [design gap closure plan](DESIGN_GAP_CLOSURE_PLAN.md), for guide cases
EI-17 and EI-18. Who can use it is the same as for [the notice and objection](M24_TRANSITION_NOTICE.md).

EISC records what the district's papers and the people involved say. It decides no eligibility and sends nothing.

## The steps

| Step | Also records |
| --- | --- |
| Conference invitation sent | |
| Conference held | |
| Parent signed the preschool referral | |
| Parent declined the preschool referral | |
| District response | |
| Preschool evaluation update | Whether the assessments are finished, what is still missing, whether the parent took part |
| Committee (CPSE) decision | Eligible or not |
| IEP written | |
| Family choice | Preschool special education, staying in EI where allowed, or other community supports |
| Placement | Where |
| Preschool services started | |

Each step has its day (not in the future), who said so or which paper shows it, and what it says.

## Rules

- An invitation is not a held conference. Each is its own step.
- A declined referral is recorded as such. It creates no objection, no withdrawal and no extension, and EI services
  go on (EI-17). A referral signed later counts instead.
- An evaluation update with finished assessments and a missing form is not a committee decision (EI-18).
- An IEP and a placement need a committee decision of eligibility on or before their day. A start needs a placement.
  The newest committee decision is the one shown.

## Records and security

`transition_step` keeps its history, is closed to the web application's database login and is in the reviewer
export. Each save writes an audit event. The web application can call only `eisc_transition_step` in addition to
the functions of part 1. A repeated save after a lost answer is one record.

## Upgrade

Apply migrations up to `20270119100000_TransitionSteps`, then rerun `deploy/sql/provision-runtime-role.sql`.
`Update-EiscDatabase.ps1` does both. Rebuild the web app too.

Acceptance: `M24_TRANSITION_STEPS_PASS` (`--transition-steps-only`, also part of the native matrix) and one step of
the [browser walkthrough](M16_INTERACTIVE_ACCEPTANCE.md).
