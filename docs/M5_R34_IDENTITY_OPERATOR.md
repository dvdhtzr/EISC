# R3.4B3B2 — Pre-admission identity operator

Since M20, supervisors can also verify an identity [in the browser](M20_REFERRALS.md).

An administrator registers a time-limited `referral_identity_scope` for a specific
agency, referral evidence and enrolled supervisor. No runtime or packet operator
can grant scope. Revocation closes access; overlapping live grants fail closed.
Use the existing dedicated login binding and `EI.Ingest referral-identity-review`
in a protected offline environment. Retain the request ID, expected review version,
protected inspection copy and explicit finding. The adapter verifies the registered
referral object's digest, rechecks scope before inspection and registration, and
preserves reviewed identity evidence and exact request/scope provenance. The database
rejects stale or conflicting requests independently. A hold may retain a missing
birth date; verification requires an already verified person and official number.
The existing identity guard independently rejects duplicate numbers and ambiguous peers.
No automatic admission, merge, consent or external submission occurs. The coordinator
must perform separate explicit admission using the latest qualifying review. An
admitted referral is no longer accessible through this pre-admission command.

Privileged initial referral registration and scope administration remain manual;
no production identifier policy or source system is presumed approved. Human review
is not cryptographic proof of official identity. Peer IDs/numbers must already be
independently known, not discovered through unrestricted searches. Post-admission
identity correction and the browser queue remain separate work.
