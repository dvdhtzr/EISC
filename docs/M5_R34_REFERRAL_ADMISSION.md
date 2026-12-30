# M5-R3.4A - Verified referral admission and original clocks

Since M20, staff do this [in the browser](M20_REFERRALS.md), under the same rules.

Prepared, not yet qualified. Original brief pages 3-5 and 20; R3.4 A01-A10.

A verified referral admission atomically creates the case, its three initial
scopes, four policy-backed tasks and immutable receipt/audit. A missing or
ambiguous policy fails closed before any case is admitted. Existing schedule
requests adopt the same tasks using the policy knowledge time of admission.
The case queue exposes the tasks immediately. No change to the existing
certificate/agent admission contract or to the established calendar convention.

The runtime database guard independently blocks incomplete child identity,
an existing nonclosed case for the exact child, and a possible duplicate
child with identical normalized display name and birth date. This is a
conservative hold, never an automated merge. Independently registered
referral evidence remains available for human resolution; no case is
created and no case access is granted by a held referral. This is not yet
an identity-resolution UI or a comprehensive official EI-number matcher.

Remaining R3.4: intake registration/identity resolution and decision-maker
authority, separate verified intake dates and contact/appointment evidence,
exception review and resume, late-referral routing, supervisory queue,
scoped temporary coverage/reassignment and complete browser qualification.
Evaluation packet warnings and health follow-up scheduling also use the
captured clock for newly admitted cases. No statutory exception, positive extension, signature or AI authority
is implied. Production policy values require independent approval.
