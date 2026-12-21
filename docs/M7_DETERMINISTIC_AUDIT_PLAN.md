# M7 deterministic audit/export plan

M7 starts with a deterministic packet contract. The existing M4 administrative
boundary already authenticates an explicit supervisor assignment and verifies
the PostgreSQL audit chain, but previously returned `audit_export_deferred_m7`
without producing an export.

## Current slice

- `AuditExportPacketBuilder` orders audit entries by authoritative sequence.
- JSONL is UTF-8, compact, newline-delimited, and content-hashed.
- The manifest records agency, case, purpose, entry count, JSONL hash, a
  six-year retention deadline, and a legal-hold flag.
- No case-document bytes, prompts, model responses, or network access are part
  of the packet contract.
- The builder is pure and reproducible: the same inputs produce the same JSONL
  and manifest.

## Next slices

1. Read the assigned case's audit rows through the scoped repository and persist
   the manifest/JSONL as an `exports` blob with an idempotent release receipt.
2. Add a dry-run retention sweep that proposes dispositions and never deletes
   records in v1; legal hold suppresses a disposition proposal.
3. Expose parent-inspection export through the existing assigned supervisor
   boundary, with an explicit parent-inspection purpose and audit emission.
4. Add byte-for-byte verification and a release-block test for tampered JSONL or
   manifest bytes.

This is deterministic infrastructure. It does not enable AI or accept a model
decision as an authorization, eligibility, billing, or release decision.
