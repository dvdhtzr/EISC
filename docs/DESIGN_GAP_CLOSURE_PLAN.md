# EISC design gap closure plan

Approved by dave on December 30, 2026.

## Where things stand

EISC meets 72 of the design's 138 requirements today, and 73 once [PR 41](https://github.com/dvdhtzr/EISC/pull/41) is merged. The other 65 are sorted below into eleven milestones, an AI track that stays off, and work only an agency can unlock.

| Result | Review of December 30 | After PRs 39 to 41 |
| --- | --- | --- |
| Met | 68 | 73 |
| Partly | 31 | 31 |
| Missing | 31 | 26 |
| Trial only | 4 | 4 |
| Different by decision | 2 | 2 |
| Not started | 2 | 2 |

The reviewer export closes all five open rows of design page 15. The sixth row it touches, a supervisor reconstructing the worked example (page 23), moves from missing to partly, because nobody has tried it yet.

**The main finding is that a new case cannot be started outside the demo.** The referral, change request and approval steps look half built, because their API routes and tables exist. Each one needs a verified record first, and only the tests can create that record. Plans, consents, services and dated policy values also exist only in tests and the demo data. This is why the plan starts with entry screens and leaves billing for later.

The ratings come from reading code on `main` at `1e6225f`. No second person has checked them.

## Decisions

### Settled

dave approved the plan, with these decisions, on December 30, 2026.

| # | Question | Decision | Needed before |
| --- | --- | --- | --- |
| 1 | May a signed-in supervisor verify documents in the browser? Today most evidence needs a separate offline login and command. | Yes. Signed-in supervisors verify documents in the browser instead of through the offline command. As in coverage (M13) and billing (M14), the database checks the supervisor, the case assignment and their independence. | M19 |
| 2 | How should disposal work when history can never be changed or deleted? | Remove the child's documents and identifying details after an approved request. Keep the audit entries and hashes. | M27 |
| 3 | Who keeps the recovery key for encrypted backups? | A key file kept apart from the backups, with a second copy held by another person. A lost key means a lost backup. | M27 |
| 4 | Is one agency per installation, with EISC's own accounts, still right? The design asks for agency switching and single sign-on. | Keep both as they are. Revisit single sign-on when an agency names its sign-in system. | M27 |
| 5 | Should EISC get the AI draft review screen (design page 28) now? | No. Leave it until an agency permits AI in writing. | No milestone waits for it |
| 6 | Should this plan be added to the EISC repository? | Yes, as this document. | Done |

### For an agency

The milestones use clearly marked invented values until an agency answers these.

| Question | Used in | Until then |
| --- | --- | --- |
| Which deadlines, rates and program rules are approved, with source and dates? | M19, M25, M26 | Invented policy values, labeled as such |
| Does the first billing unit start at five or six minutes? The regulation and the state guide differ (design page 13). | M25 | Six minutes, the cautious reading |
| Which forms and note templates does the agency use, including the NYC start-status form? | M23, M29 | A generic form with the facts named in the design |
| Who may clear an evaluation deficiency, and which qualifications count? | M22 | An independent supervisor |
| How long is each kind of record kept, and who approves disposal? | M27 | Six years, with no automatic disposal |
| Who is told about an exposure, and by when? | M27 | NYC's one-week limit from the design, with invented contacts |
| Which exports from ProviderSoft or Swellby may be used, and what do they contain? | M28 | One invented file format |

## Milestones

The numbers continue from M18, the reviewer export. M19, M20 and M21 come first, in that order. After M19, billing (M25) and records (M27) can also start.

| Step | Milestones |
| --- | --- |
| 1 | M19, after PR 41 |
| 2 | M20, M25 and M27, each after M19 |
| 3 | M21, M22 and M28, each after M20 |
| 4 | M23 after M21 and M22, M24 after M21, M26 after M21, M22 and M25 |
| 5 | M29, after all others |

### Rules for every milestone

- Windows only, AI off, invented data only.
- One branch and one or more small pull requests. dave merges.
- `tests\Invoke-LocalCi.ps1` passes on dave's PC, along with the database suites and the browser walkthrough.
- Each new record keeps its history, is refused to the wrong role or case, and appears in the reviewer export.
- Each new screen survives a lost connection without saving twice, and passes the accessibility checks.
- Backup and restore still work, and the staff guide is updated.

### M19: Policy values and documents

**Goal:** staff can enter what every later step depends on. **Needs:** PR 41 merged. Decision 1 is settled.

- A page to enter policy values with source, section and dates. A second person approves them.
- A page to upload a document and have an independent supervisor verify or reject it. It also covers the intake, signing, staffing and first-visit evidence that needs an offline command today.
- A document request with separate steps: requested, sent, returned, verified. A sent form never counts as a signed one.
- Verification of who may make decisions for the child, moved from the offline command to the browser.

**Acceptance tests**

1. A policy value entered by one person has no effect until another approves it. A later version does not change earlier calculations.
2. A supervisor cannot verify their own document, or one on a case they coordinate.
3. A letter filed as a progress report leaves the progress report request open (guide case EI-15).
4. A caregiver without verified authority cannot be recorded as the consent signer.

### M20: Intake and family record

**Goal:** admit a referral in the browser. **Needs:** M19.

- Referral entry, a check for conflicting identities, admission and the first coordinator.
- Child and family details: address with history, caregivers, language, and name corrections that keep the old name in history only.
- Insurance information and the notices given to the family.
- The two-day assignment check, next to the existing 7, 30 and 45-day clocks.

**Acceptance tests**

1. In an empty test database, a September 1 referral is admitted in the browser. Day 45 is October 15 (T01).
2. A second referral with the same EI number and a different birth date is held, and no case is created.
3. A corrected name appears everywhere, no second child is created, and the unsent change form stays open (EI-02).
4. A new address leaves the signed plan unchanged and flags the difference (EI-11).
5. An assignment not checked within two days appears in the supervisor's queue.

### M21: Family plan, consent and services

**Goal:** enter the plan the family signed. **Needs:** M20.

- Plan with functional outcomes, services, first authorizations and dates.
- Consent per service, showing purpose, recipients, permitted details and withdrawal.
- On the coordinator's screen, when each fact was last verified and by whom.
- Therapist offers received before a plan exists, kept apart from authorized services.

**Acceptance tests**

1. The worked example on design page 7 is entered by hand in the browser and matches the seeded DEMO-001.
2. The family accepts speech and declines another service. Only speech can be staffed.
3. An offer of two weekly visits before the plan meeting shows no approved visits and no start (EI-06).
4. The first-visit task still closes only on verified delivery (T02).

### M22: Evaluation entry

**Goal:** the evaluation team works in the browser. **Needs:** M20.

- Browser entry for the team, pathway, family assessment choice, language and interpreter, five domains and team conclusion.
- Evaluation appointments, with planned, cancelled and completed kept apart.
- Flags for ages, names, units, instruments or dates that disagree between reports.
- Submitted, returned, accepted and distributed as four separate events, including delivery of each report version to the parent.

**Acceptance tests**

1. A packet goes from assignment to distribution without an offline command.
2. Two reports with different birth dates raise a flag that names both sources. EISC corrects neither.
3. A receipt for report version 1 does not close delivery of version 2 (EI-05).
4. Two cancelled visits and one uncertain visit count as two cancellations (EI-03).
5. An eligible conclusion creates no service or authorization (EI-04).

### M23: Changes, reviews and service follow-up

**Goal:** handle a plan change without rewriting history. **Needs:** M21, and M22 for supplemental evaluations.

- Change requests, routing, and pending, returned, denied and approved decisions, with reason and rights follow-up.
- A side-by-side check of the official new plan against the request and the consent. Conflicting dates go to billing, and earlier claims are checked again after a retroactive change.
- A task as soon as consent is withdrawn.
- Six-month and yearly reviews, with a reminder at least two weeks before the plan expires, and tracking of requested progress reports.
- Supplemental evaluations with their own authorization and 30-day clock.
- The start-status form with its filing receipt, planned provider leave, and missed and make-up visits.

**Acceptance tests**

1. A signed reduction leaves the authorization unchanged until the official change takes effect (T10).
2. A supplemental evaluation without an authorization date shows no due date (EI-12).
3. A plan ending in 15 days with no review booked appears in the coordinator's and supervisor's queues.
4. Withdrawing consent for speech raises a task the same day and leaves other services alone.
5. Services that resume do not mark two missed visits as made up (EI-11).
6. A draft start-status form does not count as filed (EI-09).

### M24: Transition and closing

**Goal:** record the move to preschool and the official exit. **Needs:** M21.

- Entry for the conference, invitation, district response, evaluations, IEP, placement and preschool start.
- Document transfer with an exact list of what was sent, and separate permission for the evaluation reports.
- The 30-day period for a written objection, checked before any notification.
- Closing reason, requested date and official exit as separate facts, and the evidence for staying to August 31 or December 31.

**Acceptance tests**

1. A notification is refused until 30 full calendar days have passed since the notice. After that, with no objection, it is allowed.
2. A written objection blocks only the notification (T07).
3. A receipt for five forms leaves the evaluation reports undelivered (EI-16).
4. A withdrawal signed on June 8 and sent on June 9 shows no official exit (EI-19).
5. An ineligible child is closed as ineligible, never as withdrawn (EI-20).

### M25: Billing foundations

**Goal:** follow coordination claims through denial, deposit and deadline. **Needs:** M19. EISC still sends no claim and moves no money.

- Billing entity, agreement, enrollment and the person who delivered the service.
- Payer route: Medicaid, municipal escrow, fiscal agent.
- Separate checks for credentials, orders, signatures and notes before release.
- Rejected, denied and partly paid lines with the payer's original reason codes.
- Deposits, matched to remittances, with unmatched ones to investigate.
- The 90-day filing deadline and the relief pathway.
- Time shared between siblings, confirmed in the browser.

**Acceptance tests**

1. The worked example still gives 16 minutes, 2 units and $38.18 (T04), and its correction still flags $19.09 (T06).
2. A line without a current enrollment is held and names who must act.
3. A denial keeps its original code, and the line cannot be sent again without a recorded correction.
4. A deposit $5 below its remittances stays open as unmatched.
5. A service on October 26 shows January 24 as day 90. Relief does not change that date.
6. One 20-minute call about two siblings is split between them and never counted twice.

### M26: Evaluation and visit claims

**Goal:** bill the two other kinds of work. **Needs:** M21, M22 and M25.

- One claim per evaluation, however many visits it took.
- Visits checked against the authorization, the signed session note and the caregiver log.
- Rates per activity, and the 4% modifier by ZIP code and delivery conditions.

**Acceptance tests**

1. An evaluation with three visits gives one claim. A second one is refused.
2. A visit without a signed session note is held. So is one shorter than authorized.
3. The modifier applies to an eligible visit in a listed ZIP code, and never to coordination.
4. A parent's report of a visit does not make it billable.

### M27: Records and security

**Goal:** handle records as an agency would have to. **Needs:** M19, decisions 2 to 4.

- Parent inspection requests with the 10-day limit, the five-working-day copy rule, delivery and disputes.
- Retention dates, legal holds, amendment and destruction requests, and tracked disposal, including backups.
- An exposure record: stop access, list who viewed the file, notify and keep receipts.
- Encrypted backups, and a check that reports whether the disk is encrypted.
- A test that logs and web addresses contain no child details, and a decision on where expiring file links are still needed.

**Acceptance tests**

1. An inspection request shows its due date, and closes only with a recorded delivery.
2. A legal hold blocks an approved disposal.
3. After disposal in a disposable database, the documents are gone, the audit chain still verifies, and a restored older backup shows the disposal as outstanding.
4. In an exposure drill, access stops at once and the list of viewers matches the audit history.
5. A backup cannot be read without the key, and restores with it.
6. A full walkthrough leaves no invented name, birth date or EI number in any log.

dave's PC runs Windows Home, which has no BitLocker management. The disk check can be tested there, but full disk encryption needs an agency's Windows Pro or Server machine.

### M28: State records and file comparison

**Goal:** compare EISC with other systems without connecting to them. **Needs:** M20.

- The last verified EI-Hub value with its date, and a discrepancy ticket with its outcome.
- Read-only import of an invented export file, compared field by field with EISC.
- One manual transfer record for every destination, showing "awaiting confirmation" until a receipt arrives.

**Acceptance tests**

1. Importing a file with one changed date and one missing case reports exactly those two differences and changes no case record.
2. Importing the same file twice adds nothing.
3. A transfer without a receipt stays "awaiting confirmation".

### M29: Measures, templates and full rehearsal

**Goal:** finish the design's prototype stage. **Needs:** all milestones above.

- Mapping of other note templates to the same contact facts.
- Measures from existing timestamps: overdue callbacks, time to a complete packet, return rate, age of open tasks. Documentation time needs a start and stop that staff can see.
- One rehearsal of the whole path on invented cases, in the browser only.

**Acceptance tests**

1. After installation, a new invented case goes from referral to closing with no SQL, API call or offline command.
2. A supervisor who did not build EISC explains the $38.18 line from the export alone. The design's target is under 10 minutes.
3. All 25 guide cases are entered with AI off, and the scored facts that EISC should hold match the answer key.
4. Each measure matches a count done by hand on the invented cases.

## Agency-only stages

Each of these stages needs a willing agency, so none can be finished on dave's PC with invented data. Stages C to E also need the agency's written approval.

| Stage | What happens | What must exist first |
| --- | --- | --- |
| A. Discovery (page 23) | The agency confirms roles, forms, evidence, time rules, data rights and baseline measures. A billing lead explains a real type of rejection. | An agency. The demo is enough, so this can run beside the milestones. |
| B. Approval (pages 16 and 17) | The privacy, security, billing and program leads approve the rules, hosting, contracts, retention and response plan. | Stage A, M27 |
| C. Workflow pilot (page 23) | EISC compares a limited, approved input with the agency's existing record, read-only. AI stays off. | Stage B, M28, M29 |
| D. Limited handoff (page 23) | Reviewed items move through one supported interface, with counts, totals and receipts reconciled. | Stage C, vendor approval and a vendor test system |
| E. Optional AI trial (pages 16, 21 and 23) | Drafts run beside normal notes, and reviewers check them. | Written clearance for that exact use, the review screen, and a new decision to turn AI on |
| F. Buying decision (page 24) | Two baseline weeks are compared with four pilot weeks. | Stage C, the measures from M29 |

Single sign-on also waits for an agency, because it depends on that agency's sign-in system.

## AI track, kept off

Seven requirements depend on AI drafting: one on page 4, four on page 21 and two on page 28. EISC cannot run a model today, and no milestone changes that. The separate drafting trial on invented cases can continue outside EISC. Its two open steps are listed under the reviewer guide.

## Where each open requirement goes

All 65 open requirements of the review have one place in this plan.

| Place | Count | Requirements, with design page |
| --- | --- | --- |
| M19 | 2 | Decision-maker's rights (3), policy record (19) |
| M20 | 4 | Two-day assignment check, admission, address and caregiver and language, insurance (5) |
| M21 | 4 | Facts before a call, when each fact was verified (4), outcomes, services and first authorizations (7) |
| M22 | 8 | Team, pathway, family assessment, language, five domains, conclusion, inconsistencies, packet events (6) |
| M23 | 7 | Supplemental evaluation (5), missed start (8), change request, withdrawn consent, decisions, plan comparison, six-month and yearly review (10) |
| M24 | 4 | 30-day objection, conference to service start, document transfer, exit and continuation (11) |
| M25 | 8 | Billing entity, payer route, deposit matching (12), sibling time (13), separate checks, payer states, unmatched deposits, 90-day clock (14) |
| M26 | 4 | Evaluation and visit rates, 4% modifier (12), one claim per evaluation, visit checks (14) |
| M27 | 6 | Encryption, expiring links, logs, retention, parent inspection, exposure (17) |
| M28 | 3 | Import and comparison, EI-Hub value, manual transfer (18) |
| M29 | 3 | Note templates (9), reconstruction by a supervisor (23), measures (24) |
| AI track | 7 | Draft from the same facts (4), validation, review screen, locked test, logging (21), draft screen, T11 (28) |
| Agency | 3 | Single sign-on (17), discovery, workflow pilot (23) |
| Closed by decision | 2 | Agency switching (4), AI per task and agency (16) |

The review did not list these lines of the design. The plan adds them:

- Progress reports and justifications before a change (page 10): M19 and M23
- Claims checked again after a retroactive change, and conflicting service dates (page 10): M23
- Address history (page 19): M20
- Parent requests to amend or destroy records (page 17): M27
- AI help for evaluators, plan comparison and family explanations (page 21): AI track, after separate approval

## The reviewer guide

`EI_25_Review_Guide.pdf` tests an AI assistant, not EISC. Its 25 invented cases are also a good check of whether EISC can hold the facts with AI off. Today it can fully do so for 4 cases, partly for 18, and not for 3.

### What the guide asks of an AI test

| Guide step | State |
| --- | --- |
| One case per run, answer key hidden, no outside actions (page 1) | Met by the drafting trial |
| Model, version and prompt recorded (page 1) | Met |
| 100 facts, format and evidence scored (page 28) | Met |
| Same cases used to compare models (page 29) | Met |
| A person reads every draft and marks critical errors (pages 1 and 28) | Not done. The trial's notes say no person has reviewed them. |
| Change one fact and run again (page 1) | Not found in the trial |
| AI switched off means no model requests (pages 27 and 29) | Met by T08 |

The two open steps can be done outside EISC at any time. The first needs dave or Cleveland to read 25 drafts.

### The 25 cases with AI off

These ratings come from reading the code, not from entering the cases.

| Case | Today | What is missing | Milestone |
| --- | --- | --- | --- |
| EI-01 No confirmed evaluation date | Partly | Evaluation appointments | M22 |
| EI-02 Corrected name | No | Name correction, forms sent but not returned | M19, M20 |
| EI-03 Evaluator on the way | Partly | Cancelled and uncertain visits | M22 |
| EI-04 Two reports differ | Partly | Browser entry of findings and conclusion | M22 |
| EI-05 Corrected report | Partly | Delivery of each version to the parent | M22 |
| EI-06 Offer before the plan | Partly | Offers without an authorized service | M21 |
| EI-07 Provider leave | Partly | Leave that is planned but has not begun | M23 |
| EI-08 Partial hours | Yes | | |
| EI-09 First visit in one service | Partly | Start-status form and filing receipt | M23 |
| EI-10 Monthly monitoring | Yes | | |
| EI-11 Services resumed | Partly | Address history, make-up visits | M20, M23 |
| EI-12 Supplemental evaluation | No | Its authorization and clock | M23 |
| EI-13 Preferred therapist | Partly | Entry of a provider change request | M23 |
| EI-14 Temporary coverage by a therapist | Partly | Entry of the temporary authorization | M23 |
| EI-15 Letter in the report slot | No | Progress report requests | M19, M23 |
| EI-16 District receipt | Partly | Entry of the transfer and its list | M24 |
| EI-17 Declined preschool referral | Partly | The declined referral as its own fact | M24 |
| EI-18 Missing health form | Partly | Preschool evaluation progress | M24 |
| EI-19 Withdrawal in transit | Partly | Requested date apart from official exit | M24 |
| EI-20 Ineligible, unsigned form | Partly | Closing reason, form not returned | M19, M24 |
| EI-21 Blank prescription form | Partly | Prescription request. The 16 minutes and 2 units work. | M19 |
| EI-22 Missing attendance page | Partly | Attendance page request. The overlap hold works. | M19 |
| EI-23 Paid calculation changes | Yes | | |
| EI-24 Request for the address | Yes | | |
| EI-25 Video visit and queued draft | Partly | Video consent and goal correction. The AI stop works. | M21, M23 |
