// What the narrator says. A card is a still page; a scene is played in scenes.mjs.
export const videos = {
  staff: { title: 'EISC for staff', parts: [
    { card: 'staff-open', eyebrow: 'STAFF WALKTHROUGH', title: 'Your day in EISC', sub: 'Coordinators, evaluators, supervisors, billers and administrators', lines: [
      'Welcome to EISC, the Early Intervention Service Coordinator.',
      'This walkthrough follows one invented case through five jobs: coordinator, evaluator, supervisor, biller and administrator.',
      'Everything you will see is synthetic. No real family appears in this video.'] },
    { scene: 'staff-signin', label: 'Signing in', lines: [
      'Everyone signs in the same way. Type your username and your password, then choose Continue.',
      'Next, open the authenticator app on your phone and type the six digit code. Each code works once.',
      'You are in. The top bar shows your agency, the kind of data you are looking at, and that AI is off. Your name and role are on the left.'] },
    { card: 'staff-coordinator', eyebrow: 'PART 1', title: 'The coordinator', sub: 'Find what is waiting, record what happened, keep the promise', lines: [
      'We start with the service coordinator, who follows a family from referral to the first visit and beyond.'] },
    { scene: 'staff-queue', label: 'Coordinator / Work queue', lines: [
      'The work queue is your starting point. The counts at the top show what is overdue, what is outstanding, and how many cases you hold.',
      'Coordination attention lists decisions that need a look, such as a service with no confirmed start.',
      'Your tasks are the commitments with a deadline. Overdue work is marked in red, and it keeps its original due date.',
      'Choose Open case to see the whole story.'] },
    { scene: 'staff-case', label: 'Coordinator / Case workspace', lines: [
      'This is the case of Maya Example. The next action sits at the top, with its owner and its due date.',
      'Service status keeps every service on its own line. Special instruction has started. Speech has been accepted by an agency, but its first visit is not confirmed.',
      'Below are the latest contacts, and who reported each fact.',
      'Outstanding commitments are the open tasks on this case, and the case history keeps every event.'] },
    { scene: 'staff-contact', label: 'Coordinator / Document a contact', lines: [
      'You have just spoken with the mother. Choose Document contact, and pick what kind of contact it was.',
      'Enter when it took place.',
      'Write down what was actually said, and choose who reported it. Here it was the parent.',
      'When a fact comes from a parent, also select the person you spoke to.',
      'Then record what you promised to do, and by when. That promise becomes a task.',
      'Save the contact. EISC confirms that it was stored, and you acknowledge it.',
      'The promise is now in your commitments, in your own words.'] },
    { scene: 'staff-firstvisit', label: 'Coordinator / Confirm the first visit', lines: [
      'Some tasks cannot be closed with a note alone. Confirming a first visit is one of them.',
      'It needs evidence that a supervisor has already verified. Here, that evidence is on file, so you can select it.',
      'Close the task, and acknowledge the result.',
      'The speech service now shows a confirmed first visit. An accepted referral or a planned appointment would not have been enough.'] },
    { scene: 'staff-closing', label: 'Coordinator / Closing a case', lines: [
      'When a child is leaving the program, open the closing steps from the case.',
      'The page calculates the preschool dates, and tells you exactly what still stands in the way. Here, a task is open and the approval to close is missing.'] },
    { card: 'staff-evaluator', eyebrow: 'PART 2', title: 'The evaluator', sub: 'See what the evaluation packet still needs', lines: [
      'The evaluator has a separate workspace, limited to the cases an administrator assigned.'] },
    { scene: 'staff-evaluation', label: 'Evaluator / Evaluation', lines: [
      'The evaluation queue shows each case, its referral date, and what is outstanding before the packet can be reviewed.',
      'On the evaluation page, each part of the evidence has its own panel: the team, language and access, and the five developmental domains.',
      'The packet checklist shows every document, one by one. Until each required item is verified, release stays on hold.',
      'Documents and reviews are registered with the offline review commands. This page shows you the result.'] },
    { card: 'staff-supervisor', eyebrow: 'PART 3', title: 'The supervisor', sub: 'Unblock the work, cover absences, approve what is billed', lines: [
      'The supervisor watches over the cases of other coordinators.'] },
    { scene: 'staff-coverage', label: 'Supervisor / Temporary coverage', lines: [
      'The supervision queue starts with cases that need attention. You can also show all of them.',
      'Open a case to arrange cover for an absent coordinator. Choose who covers, until when, and why.',
      'Start the coverage. Only the selected follow-up tasks are shared, and only until that time.',
      'The deadlines have not moved. Covering a task never resets its clock.',
      'The covering coordinator finds the case under Temporary coverage, with just those tasks.'] },
    { scene: 'staff-approve', label: 'Supervisor / Billing review', lines: [
      'Supervisors also check billing. Under Billable activity, compare the recorded time of a call with its source.',
      'Name the document you checked, confirm the minutes, and save.',
      'You cannot confirm work that you recorded yourself. Someone independent has to do that.'] },
    { card: 'staff-biller', eyebrow: 'PART 4', title: 'The biller', sub: 'From recorded minutes to a reconciled payment', lines: [
      'The biller takes over once the activity is confirmed.'] },
    { scene: 'staff-billing', label: 'Biller / Billing line', lines: [
      'The billing queue shows every line, what it is worth, and who has to act next.',
      'Open a line. Two calls, of nine and seven minutes, make sixteen counted minutes. Under the sample rule that is two units, or thirty-eight dollars and eighteen cents.',
      'Only the next allowed step is offered. First, validate eligibility with the evidence that the supervisor registered.',
      'Then review the line for release.',
      'Then record the submission. EISC itself sends no claim and moves no money. It records what you did, and the evidence for it.',
      'Each step appears in the history, with the person and the time.'] },
    { card: 'staff-admin', eyebrow: 'PART 5', title: 'The administrator', sub: 'Accounts, roles and access to cases', lines: [
      'Finally, the administrator decides who can sign in, and who can open which case.'] },
    { scene: 'staff-accounts', label: 'Administrator / Accounts', lines: [
      'To add a colleague, enter a username, a permanent account ID and a role.',
      'Add a temporary password, and hand it over privately. It works for twenty-four hours, and only for setup.',
      'The new person chooses their own password and connects their own authenticator. You never see either one.',
      'A role alone opens no case. For that, go to Case assignments and open the case.',
      'Each kind of access is granted on its own, and can be ended here at any time.'] },
    { card: 'staff-close', eyebrow: 'IN SHORT', title: 'Record it once. Keep the promise. Leave the evidence.', sub: 'The staff guide has the step-by-step instructions for each role', lines: [
      'That is EISC from end to end. Record what happened once, keep the promise, and leave the evidence behind.',
      'The staff guide covers each step in writing, including what to do when a save is interrupted. Thank you for watching.'] }
  ] },

  buyers: { title: 'EISC for agencies', parts: [
    { card: 'buyers-open', eyebrow: 'OVERVIEW FOR AGENCIES', title: 'Nobody has called about speech', sub: 'How EISC keeps a family from waiting unseen', lines: [
      'A parent calls. Nobody has contacted them about speech therapy.',
      'The agency has an authorization on file. So who accepted the case, who promised to call back, and did a therapist ever arrive?',
      'EISC is built to answer those questions. It follows one authorized service from referral to the first visit, and on to payment.',
      'The family in this video is invented. The screens are the working product.'] },
    { scene: 'buyers-queue', label: 'The coordinator’s morning', lines: [
      'This is what a coordinator sees first. Not a list of files, but a list of what is waiting, with overdue work in red.',
      'One click opens the case. Every service has its own status, so a stalled speech referral cannot hide behind another service that is going well.'] },
    { scene: 'buyers-contact', label: 'One call, recorded once', lines: [
      'After a call, the coordinator writes down what was said and who said it.',
      'The next step goes in the same form, with a date.',
      'One entry becomes a note, a task with a deadline, and part of the permanent history.'] },
    { scene: 'buyers-firstvisit', label: 'Closed only on evidence', lines: [
      'The task to confirm a first visit stays open until a supervisor has verified that the visit took place.',
      'A booked appointment is not enough. That is how EISC keeps a waiting family visible.'] },
    { scene: 'buyers-evaluation', label: 'The evaluator’s checklist', lines: [
      'Evaluators have their own workspace. It lists every document that the evaluation packet needs, and shows what is still missing.',
      'Nothing is marked complete just because a file exists. Someone has to verify it, and until then the packet stays on hold.'] },
    { scene: 'buyers-supervisor', label: 'The supervisor’s view', lines: [
      'Supervisors see late work across the cases assigned to them. When someone is away, they can hand over selected tasks for a limited time.',
      'The original deadline always stays in view.'] },
    { scene: 'buyers-billing', label: 'An amount you can explain', lines: [
      'For billing, each line shows the calls behind it, the counted minutes, the units and the amount.',
      'Steps cannot be skipped, and supervisors cannot approve work that they recorded themselves.',
      'Every approval names the person who gave it. When a payer asks about a charge months later, the answer is already on the page.'] },
    { card: 'buyers-deploy', eyebrow: 'HOW IT RUNS', title: 'On your computers, under your control', points: ['Runs on Windows, inside one agency', 'Designed to work without an internet connection', 'A password and an authenticator code for everyone', 'AI is off and cannot be switched on in this version'], lines: [
      'EISC runs on Windows, inside your agency, and is designed to work without an internet connection.',
      'Everyone signs in with a password and an authenticator code, and opens only the cases assigned to them.',
      'Artificial intelligence is switched off, and cannot be switched on in this version.'] },
    { card: 'buyers-limits', eyebrow: 'WHERE IT STANDS', title: 'What to know before a pilot', points: ['Tested with synthetic data only', 'Not yet approved for real records', 'No connection to EI-Hub, ProviderSoft or Swellby', 'Records claims and payments, but sends none'], lines: [
      'Some things to know. So far, EISC has been tested with synthetic data only. It is not yet approved for real family records.',
      'It does not connect to EI-Hub, ProviderSoft or Swellby. It records claims and payments, but it does not send them.'] },
    { card: 'buyers-close', eyebrow: 'NEXT STEP', title: 'Bring one recurring problem', sub: 'Start with a demonstration on invented cases, then plan a limited pilot', lines: [
      'A good first step is a demonstration on invented cases, built around one problem your team meets every week.',
      'Then agree on what success would look like: fewer missed callbacks, faster confirmation of first visits, or less time spent rebuilding a claim.',
      'The overview document explains what a pilot would need. Thank you for watching.'] }
  ] },

  reviewers: { title: 'EISC for reviewers', parts: [
    { card: 'reviewers-open', eyebrow: 'REVIEWER WALKTHROUGH', title: 'Show me the control', sub: 'Access, evidence, history and separation, demonstrated live', lines: [
      'This walkthrough is for privacy, security and audit reviewers. It shows the main controls of EISC at work, on synthetic data.',
      'The reviewer guide names the evidence behind each one, and lists what has not been shown yet.'] },
    { scene: 'reviewers-access', label: 'Access is refused by default', lines: [
      'First, access. This evaluator has an account and one assigned evaluation, and nothing more.',
      'If they type the address of the coordinator’s case page, the server refuses it.',
      'The administration page is refused as well. The check happens on the server for every request, not only in the menu.'] },
    { scene: 'reviewers-grants', label: 'Grants and administrative history', lines: [
      'An administrator grants access one case and one purpose at a time. Each grant shows who approved it, and since when.',
      'Administrators cannot grant access to themselves.',
      'Account changes, grants and resets all appear in the administrative history, with the time and the person.'] },
    { scene: 'reviewers-emergency', label: 'Emergency access', lines: [
      'Emergency access is narrow. It names one case, one person, a reason, and at most sixty minutes.',
      'The recipient sees only a restricted summary with deadlines. No clinical documents, and no billing.',
      'The administrator can revoke it at once, and the record of the grant remains.'] },
    { scene: 'reviewers-stale', label: 'An outdated decision is refused', lines: [
      'Next, integrity. A supervisor has a billing page open. Meanwhile, the biller moves the same line forward.',
      'The supervisor now tries to confirm a payment from the outdated page.',
      'Nothing is saved, and the page says why. A decision only counts for the record the person actually saw.'] },
    { scene: 'reviewers-recovery', label: 'A lost answer does not create a duplicate', lines: [
      'Here we cut the connection just after a save, so the browser never hears back.',
      'EISC does not guess. It keeps the submission, and asks the server what happened.',
      'The contact was stored exactly once.'] },
    { scene: 'reviewers-correction', label: 'Corrections keep the original', lines: [
      'Corrections do not overwrite. The coordinator opens a contact, and enters the corrected time with a reason.',
      'After saving, the case shows the corrected version, and when EISC learned about it. The original entry stays stored in the database.'] },
    { scene: 'reviewers-ai', label: 'AI is off', lines: [
      'AI is off, and the top bar says so. The drafting page confirms that nothing was generated. The service refuses to start if someone tries to enable it.'] },
    { card: 'reviewers-separation', eyebrow: 'SEPARATION', title: 'Demo, test and live stay apart', points: ['Each database carries a permanent label', 'The service refuses to start on the wrong one', 'Demo Mode runs on the local computer only', 'Synthetic seed data cannot enter a live database'], lines: [
      'Demo, test and live installations stay apart. Each database carries a permanent label, and the service refuses to start when the label does not match.',
      'Demo Mode works on the local computer only, and the synthetic seed cannot be loaded into a live database.'] },
    { card: 'reviewers-evidence', eyebrow: 'EVIDENCE', title: 'What was tested', points: ['377 unit and 310 integration tests passed', 'Every route tried signed out and as each of six roles', 'A browser walkthrough of every role on Windows', '42 screens checked against WCAG 2.2 A and AA rules'], lines: [
      'The current version passed three hundred seventy-seven unit tests, and three hundred ten integration tests.',
      'Another suite tries every route signed out, and as each of the six roles. A full browser walkthrough also passed on Windows, with automated accessibility checks on forty-two screens.'] },
    { card: 'reviewers-open-items', eyebrow: 'STILL OPEN', title: 'What has not been shown', points: ['No real records, claims or payments', 'No independent security test', 'No test with a screen reader', 'Backups are not encrypted by EISC'], lines: [
      'Just as important is what has not been shown. There has been no use with real records, no independent security test, and no test with a screen reader.',
      'Backups are not encrypted by EISC itself. The guide lists these points, so that you can decide what to ask for next. Thank you for watching.'] }
  ] }
};
