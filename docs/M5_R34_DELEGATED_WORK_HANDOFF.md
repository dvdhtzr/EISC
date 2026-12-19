# R3.4D2C2 — Delegated nonclinical activity and primary handoff

The qualified D2C1-R2 baseline is 0be677dc26146463c858b101c57499c1caad324a
(67 markers, 208 agency audit entries).

The trusted coordination repository can record an explicit nonclinical activity
against one exact activated grant and selected open task. It revalidates the
current grant, source/approval intervals, target enrollment, original task
snapshot and case identity under the same transaction locks. Occurrence must
lie within the activation interval and cannot be in the future. An unanswered
attempt or voicemail requires an explicit future-relative retry commitment;
written updates cannot assert a conversation. Live-contact self-reports
require a currently verified case-linked parent. These are manual reports,
not independently verified actions, PAPONE signatures or confirmed milestones.

An append-only report includes exact authenticated actor, activity, summary,
next action, occurrence, retry commitment, original owner and deadline.
Exact authorized replay cannot duplicate it; changed payloads and duplicate
occurrence identities hold. After expiry or revocation, even replay is denied.
No actual outgoing phone or message operation is performed by this system.

The original/current primary with ordinary event and relevant intake scope
can read historical reports after the grant ends and record an immutable
received-for-followup or needs-correction disposition. Acknowledgement is not
independent clinical review, adoption as a standard event, or closure. A
changed disposition holds; further correction/adoption is a future explicit
workflow. No task, due date, ownership, grant, case, billing, consent or event
is changed by a report or handoff. No broad access is granted and all successful
reports, replays, reads and handoffs are audited. Direct runtime/coverage-table
access fails closed. Existing FK and append-only truncation tests include
the new dependent ledgers.

This slice implements repository and database authorization and handoff
persistence. Browser routing/CSRF mutation recovery, delegated report promotion
and independently reviewed task closure, and permanent coordinator reassignment
remain pending. No production authority is granted. AI OFF.
