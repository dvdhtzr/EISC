# R3.4D2C4B — Explicit delegated provenance reconciliation

Baseline: 7f875aaa89301220559c051652c7fa7213a3f61e (80 qualified backend markers).

The original link is immutable. A current primary coordinator may explicitly
acknowledge a current verified independent historical intake reconciliation,
bound to the exact original report, task, original primary event, current
descendant, historical closure receipt and review receipt. The reviewer is
distinct from the primary and delegate; no new review authority is granted.
The original clock, assignment, consent, billing, task closure and original
association are unchanged. No event or review is created by acknowledgement.

This deliberately covers closed intake milestones only. Other activity or
unreviewed evidence remains held. Acknowledgement requires live scope even
for replay. The read surface exposes the original immutable link alongside the
current acknowledgement only while the exact evidence and review remain current.
Later correction or source invalidation reestablishes the hold; previous rows
remain immutable. Independent historical review alone never rebinds provenance.

The runtime has execute-only access; operator roles receive no new function or
table privilege. Browser integration, other task-kind reconciliation and permanent
reassignment remain pending. AI OFF; no production authority provisioned.
