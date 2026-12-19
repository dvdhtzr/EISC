# M5 R3.4D5 — Scoped late-referral routing

The existing coordinator attention queue now routes current primary
coordinators with both ordinary events and intake assignment scopes directly
to the case's referral-routing panel. The original referral date, applicable
policy cutoff, policy identity/version and source are visible in the case
workspace. The existing transition rule distinguishes referrals after the
cutoff from referrals exactly on it. An age-boundary referral is a separate
human review route, not an automated eligibility determination.

Policy selection uses the original referral date and policy knowledge
at case creation, not today's date or the latest policy version. Missing,
ambiguous or invalid policy/eligibility bands, unverified birth date, or a
superseding admitted identity review cause a review hold. Legacy cases
without a recorded policy at creation also hold; subsequent policy
reconciliation is an independent human responsibility.

No new substantive task, deadline, notification, family choice, eligibility
decision, consent, service start authorization, exception approval, or
clinical access is created. Existing assignment-owned work continues.
The staffing timing workflow retains distinct original NYC and state clocks
and routes later projections and device applicability to independent review;
the new referral route does not replace or approve those start-date
exceptions. No production policy values are installed.

Synthetic persistence acceptance covers the exact cutoff and age boundary,
missing policy, later policy version, live intake scope, unauthorized case,
queue routing, audit and unchanged original work. The existing primary
Chromium journey additionally follows the late referral attention link into
the scoped case, displaying its original policy date and review boundary.
