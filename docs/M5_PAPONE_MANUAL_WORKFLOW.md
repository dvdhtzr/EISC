# M5-R3.3 manual PAPONE (implementation candidate)

Brief pp. 9 and 20, D01-D04. AI remains OFF.

- The six manual sections are stored with the authoritative append-only event,
  not in a second activity. Missing content stays null and is visible on review.
- The authenticated role supplies the title label; verified person records supply
  author/service recipient names. Actual participant and contact recipient are
  separately selected from case history; the repository rechecks current
  case-linked verified identity. This does not establish legal decision rights.
- An optional exact effective case event is an evidence reference, not an
  independently reviewed document or proof of service delivery.
- Existing event, receipt, audit and explicit commitment task commit together.
  Legacy callers omit PAPONE; legacy records must not be labeled complete.
- Narrative correction requires the current version, same author, unchanged
  actual participant, facts, kind, interval, effective date and source blob.
  Earlier note versions remain visible. No duplicate task is created.
- The browser rechecks case access and current effective version before copying
  a note with its metadata. Copy is local only; there is no submission.
- Manual notes are always unsigned, with a separate nullable signing time.
  Authorized external signing receipt/evidence and its independent validation
  are still pending. Do not infer a signature, clinical approval or billing
  eligibility from capture, review, correction or copy.

Qualification: `--papone-only` on a fresh synthetic database, targeted domain
contracts, full solution and web builds; integrated browser/HTTP qualification
and actual browser correction/copy and signing-evidence tests remain mandatory. No M5
closeout or production deployment is authorized.
