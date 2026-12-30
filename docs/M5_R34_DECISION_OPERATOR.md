# R3.4B3B1 - Trusted decision-authority reviewer

Since M19 the same review is also possible
[in the browser](M19_DECISION_MAKERS.md), under the same rules.

The offline `EI.Ingest decision-authority-review` command uses a dedicated
non-owner packet operator login bound to one enrolled supervisor, with a live
case-specific documents_review assignment. The target contains the exact child,
person, service, plan and consent purpose, not inferred legal authority. A live
case-bound independently registered consent document, a verified document that
names the person, or a prior exact authority review is required before person details are exposed. The
operator inspects a protected local copy and explicitly records authorized,
hold or revoked, including source effective dates, relationship and finding.
The service checks scope before reading files and again before writing; the
security-definer insertion function repeats checks under the agency history
lock. Exact request ID/content replay is safe; conflicting or stale requests
are rejected. The actual verified object hash and actor are retained. Audit
records reads and decisions. No consent, signature, task or transfer is created.

No production policy or reviewer credentials are seeded. Registration of
pre-admission identity reviews requires a separate explicitly scoped path;
plan signatures and remaining consent-dependent operations remain pending.
The operator attests to inspected evidence; the tool is not a legal authority
validator. No AI or external transfer is enabled.
