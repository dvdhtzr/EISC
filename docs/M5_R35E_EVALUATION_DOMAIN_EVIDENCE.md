# M5 R3.5E — Evaluation-domain evidence

The evaluation workspace now projects one immutable human review for each
domain: physical, cognitive, communication, social-emotional and adaptive.

Each review is bound to the exact current independently reviewed MDE report
and its SHA-256 hash. A successor report makes earlier domain reviews stale;
the workspace returns `not_assessed` for the current report until each domain
is reviewed again.

Allowed dispositions are `verified`, `insufficient`, `conflicting` and
`not_assessed`. Missing, insufficient, conflicting and not-assessed domains
hold evaluation readiness. Exact replay is idempotent; a conflicting replay
is rejected. The record never infers a clinical conclusion, eligibility,
signature, approval or packet submission.

AI remains off and the feature has no production authority.
