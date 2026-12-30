# R3.3C1 — External signing receipt boundary (implementation candidate)

Since M19 a signed-in supervisor can do the same in the browser, on the
[Evidence page](M19_EVIDENCE.md), under the same rules.

Manual capture remains unsigned. This offline, independent human review binds a source receipt to the exact current PAPONE event hash and recorded author. It never creates a signature, approves billing or submits anything. Review time is the database's known time, while signing time is the actual offset-aware source timestamp. A reviewed external receipt is an attestation, not cryptographic validation by EISC.

A positive finding requires an explicit agency `policy_rule` with activity `papone_external_signing`, an exact version and `rule_json` containing `{"approved":true,"system":"<approved system>"}`. Both signing and review dates must be covered, and newer effective versions cannot be bypassed. Do not install synthetic approval in production. The offline reviewer needs an individually bound non-runtime login, active enrolled supervisor membership and live case `documents_review` assignment; self-review and superseded targets are denied. Evidence bytes are inspected, rechecked, stored and hash-verified by the existing local adapter. Rejecting evidence retains an immutable finding without signing metadata. No receipt is shared between different note versions. No runtime access to this table is granted yet.

The first batch deliberately does not change the browser projection or the capture JSON. R3.3C2 must expose reviewed status and separate signing/review timestamps on the exact authorized note, retain prior signed versions after correction, handle rejection and revocation explicitly, and qualify current-copy behavior. A successful C1 is not R3.3 closeout.

## C2 projection and review (candidate)

The case-authorized coordinator workspace receives only review metadata (not receipt bytes, raw findings or storage credentials). The raw capture JSON remains unsigned. The latest review determines the current evidence status; historical decisions and reported signing times remain visible after corrections or revocation. A live reviewer or policy invalidation changes the status to review_required, not a retroactive deletion of recorded facts. Current-copy rechecks case access, event identity and review history. A superseded note is read-only. The new browser journey uses only synthetic approvals and receipts through the actual offline reviewer adapter. No production signing approval is seeded. R3.3 closeout requires successful local qualification.
