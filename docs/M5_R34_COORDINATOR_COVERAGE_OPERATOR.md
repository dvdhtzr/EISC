# R3.4D2B2 — Offline proposal operator

The dedicated, interactive EI.Ingest commands are `coverage-candidates`,
`coverage-propose`, and `coverage-inspect`. They use the existing restricted
coverage login over the local database only. No credentials are accepted as
arguments. Use only an explicitly authorized protected terminal. Keep the
stable 32-character lowercase hexadecimal request ID and exact input order
for replay. Temporary coverage end is entered in UTC to whole seconds.
The proposal command requires explicit RECORD PROPOSAL followed by that ID.

Planning readback shows only the exact case's current primary, referral date,
proposal version, source assignment intervals and open task metadata, including
unknown or scheduled work that may block a proposal. It does not certify that
a proposed target or snapshot is eligible. Historical receipt inspection is
limited to the original proposing supervisor within current dedicated case
scope. The receipt remains proposal_only even after expiration. Both reads
are audited, and revoked scope or binding denies access. No raw table grants,
operational mutations, new assignment execution or production authority.

The existing coverage regression now exercises actual operator command
handling, explicit cancellation before connecting, exact persisted receipt
readback, scope and lifecycle revocation, and audit integrity.
