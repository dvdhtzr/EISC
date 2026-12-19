# R3.4D3 — Supervisory operational attention

The authenticated supervisor work queue is a separate read-only operational
view in the existing role queue. It requires a live enrolled supervisor
account and a current, explicit case-level coordination_assignment scope.
Document review, emergency access and a supervisor role without this scope
do not confer case access. The view contains case references, original referral
dates, primary assignment status and scoped nonclinical open coordination task
metadata only; it does not expose child names, event content, documents,
consents, clinical task details or financial information.

The existing stored due timestamp determines overdue attention. Unassigned
means no recorded primary; blocked means no active eligible primary with
current events scope, or an open task whose recorded owner is not that
primary or lacks the required intake/events scope. This is a deterministic
assignment blockage, not a clinical judgment or a new inactivity deadline.
The read is audited; refreshing replaces the entire authorized snapshot,
including removing revoked cases. Filtering is presentation only. No
reminder acknowledgement, task closure, reassignment, deadline change,
consent, external communication or AI capability is introduced.

The existing fixture extends the real restricted runtime and Chromium
qualification with scoped overdue, unassigned and blocked states, purpose
denial, exact projection, revoked scope, and task/audit integrity. It uses
only isolated synthetic data. No migration or database privilege changes.

Remaining R3.4 operational gaps: permanent reassignment with immutable
ownership history and scope revalidation; late-referral routing and
applicable start-date exceptions. Production authority is not approved.
