// What happens on screen while the narrator speaks. The order matters: each video
// runs on its own fresh database, and later scenes build on earlier ones.
import { localInput } from '../../../tests/interactive/harness.mjs';

const case1 = '/cases/DEMO-001/coordinator';
export const panel = (guest, title) => guest.page.locator('section.panel').filter({ has: guest.page.getByRole('heading', { name: title, exact: true }) }).first();
export const promise = 'Call the family back about a start date for speech';
export const said = 'Mother says nobody has called about speech therapy. She prefers home visits after 3 p.m.';

// Saves on screen, and reads the confirmation as a person would.
export async function acknowledge(s, guest, result = /saved\.$/) {
  const button = guest.button('Acknowledge and return to workspace');
  await button.waitFor();
  await s.wait(900);
  await s.click(button);
  await guest.page.getByRole('status').filter({ hasText: result }).first().waitFor();
  await guest.settled();
}

async function openCase(s, coordinator) {
  await s.click(coordinator.page.getByRole('link', { name: /^Open case DEMO-001/ }).first());
  await coordinator.page.getByRole('heading', { name: 'Outstanding commitments' }).waitFor();
  await coordinator.settled();
}

async function describeContact(s, coordinator) {
  const { page } = coordinator;
  await s.type(page.getByLabel('Fact 1'), said);
  await s.choose(page.getByLabel('Reported by'), 'parent');
}

async function chooseParticipant(s, coordinator) {
  await s.choose(coordinator.page.getByLabel('Actual participant (if known)'), 'PRN-001');
}

async function promiseNext(s, coordinator) {
  const { page } = coordinator;
  await s.type(page.getByLabel('What have you agreed to do?'), promise);
  await s.set(page.locator('#commitment-due'), localInput(24 * 60));
}

export async function openTask(s, coordinator, title) {
  const row = coordinator.page.getByRole('table', { name: 'Outstanding commitments' }).locator('tr', { hasText: title });
  await s.click(row.getByRole('button'));
  await coordinator.page.locator('#completion-workspace').waitFor();
}

async function closeFirstVisit(s, coordinator) {
  const { page } = coordinator;
  const choice = page.locator('#closing-evidence');
  const value = await choice.locator('option').filter({ hasText: 'DEMO-SPEECH-FIRST' }).getAttribute('value');
  await s.choose(choice, value);
}

export async function act(s, biller, action, fill = {}) {
  const { page } = biller;
  await s.choose(page.getByRole('combobox', { name: 'Action', exact: true }), { label: action });
  for (const [label, value] of Object.entries(fill)) {
    if (typeof value === 'number') await s.choose(page.getByRole('combobox', { name: label, exact: true }), { index: value });
    else await s.type(page.getByRole('textbox', { name: label, exact: true }), value);
  }
  await s.click(biller.button(action));
  await acknowledge(s, biller);
  await biller.sees('Authorized next action');
}

async function startCoverage(s, supervisor) {
  const { page } = supervisor;
  const form = page.locator('form').filter({ has: supervisor.button('Start coverage') });
  await s.choose(form.getByRole('combobox', { name: 'Coordinator' }), 'DEMO-COORD-B');
  await s.set(form.getByLabel('Coverage ends'), localInput(8 * 60));
  await s.type(form.getByLabel('Reason'), 'Planned absence this afternoon');
  return form;
}

export const scenes = {
  // Staff
  'staff-signin': async (s, { coordinator }) => {
    await coordinator.signOut();
    const { page } = coordinator;
    await s.on(coordinator);
    await s.line(0, async () => {
      await s.type(page.getByLabel('Username'), coordinator.username);
      await s.type(page.getByLabel('Password'), coordinator.password);
      await s.click(coordinator.button('Continue'));
    });
    await s.line(1, async () => {
      await page.getByLabel('Verification code').waitFor();
      await s.type(page.getByLabel('Verification code'), await coordinator.code());
      await s.wait(2500);
      await s.click(coordinator.button('Verify and sign in'));
      await coordinator.button('Sign out').waitFor();
      await coordinator.settled();
    });
    await s.line(2, async () => {
      await s.mark(page.locator('.agency-context'));
      await s.wait(5200);
      await s.mark(page.locator('.account-panel'));
    });
    await s.unmark();
  },
  'staff-queue': async (s, { coordinator }) => {
    const { page } = coordinator;
    await coordinator.go('/queue');
    await s.on(coordinator);
    await s.line(0, async () => { await s.wait(1200); await s.point(coordinator.text('Requires attention').first()); await s.wait(1800); await s.point(coordinator.text('Current assignments').first()); });
    await s.line(1, () => s.mark(panel(coordinator, 'Coordination attention')));
    await s.line(2, () => s.mark(panel(coordinator, 'Your tasks')));
    await s.line(3, async () => { await s.unmark(); await openCase(s, coordinator); });
  },
  'staff-case': async (s, { coordinator }) => {
    const { page } = coordinator;
    await coordinator.go(case1);
    await s.on(coordinator);
    await s.line(0, async () => { await s.wait(1800); await s.mark(page.getByText('NEXT ACTION', { exact: false }).first().locator('xpath=ancestor::section[1]')); });
    await s.line(1, () => s.mark(panel(coordinator, 'Service status')));
    await s.line(2, () => s.mark(panel(coordinator, 'Latest contacts')));
    await s.line(3, async () => {
      await s.mark(panel(coordinator, 'Outstanding commitments'));
      await s.wait(2400);
      await s.unmark();
      await s.show(page.getByRole('heading', { name: 'Case history' }));
      await s.mark(panel(coordinator, 'Case history'));
    });
    await s.unmark();
  },
  'staff-contact': async (s, { coordinator }) => {
    const { page } = coordinator;
    await coordinator.go(case1);
    await s.on(coordinator);
    await s.line(0, async () => {
      await s.wait(1000);
      await s.click(coordinator.button('Document contact'));
      await s.point(page.getByLabel('Activity type'));
    });
    await s.line(1, () => s.set(page.getByLabel('Activity date and time'), localInput(-20)));
    await s.line(2, () => describeContact(s, coordinator));
    await s.line(3, () => chooseParticipant(s, coordinator));
    await s.line(4, () => promiseNext(s, coordinator));
    await s.line(5, async () => { await s.click(coordinator.button('Save confirmed contact')); await acknowledge(s, coordinator); });
    await s.line(6, async () => {
      await page.getByRole('heading', { name: 'Outstanding commitments' }).waitFor();
      await s.mark(page.getByRole('table', { name: 'Outstanding commitments' }).locator('tr', { hasText: promise }));
    });
    await s.unmark();
  },
  'staff-firstvisit': async (s, { coordinator }) => {
    const { page } = coordinator;
    await coordinator.go(case1);
    await s.on(coordinator);
    await s.line(0, () => openTask(s, coordinator, 'Confirm first visit'));
    await s.line(1, async () => { await s.wait(1500); await closeFirstVisit(s, coordinator); });
    await s.line(2, async () => { await s.click(coordinator.button('Close task with selected evidence')); await acknowledge(s, coordinator); });
    await s.line(3, () => s.mark(page.getByRole('table', { name: /service/i }).first().locator('tr', { hasText: 'SVC-SPCH-001' })));
    await s.unmark();
  },
  'staff-closing': async (s, { coordinator }) => {
    const { page } = coordinator;
    await coordinator.go(case1);
    await s.on(coordinator);
    await s.line(0, async () => { await s.click(page.getByRole('link', { name: 'Review closing steps' })); await coordinator.settled(); });
    await s.line(1, async () => { await s.mark(page.getByText(/^District notification deadline/).first()); await s.wait(2600); await s.mark(panel(coordinator, '3. Close the case')); });
    await s.unmark();
  },
  'staff-evaluation': async (s, { evaluator }) => {
    const { page } = evaluator;
    await evaluator.go('/queue');
    await s.on(evaluator);
    await s.line(0, async () => { await s.wait(900); await s.mark(page.getByRole('table', { name: 'Evaluation cases' })); });
    await s.line(1, async () => {
      await s.unmark();
      await s.click(page.getByRole('link', { name: 'Open evaluation DEMO-001' }));
      await page.getByRole('heading', { name: 'Evaluation pathway' }).waitFor();
      await evaluator.settled();
      await s.wait(1300);
      await s.mark(page.getByRole('heading', { name: 'Evaluation team and disciplines' }).locator('xpath=..'));
      await s.wait(1500);
      await s.mark(page.getByRole('heading', { name: 'Specialist, language and evaluation feasibility' }).locator('xpath=..'));
      await s.wait(1200);
      await s.mark(page.getByRole('heading', { name: 'Five-domain evaluation evidence' }).locator('xpath=..'));
    });
    await s.line(2, async () => { await s.unmark(); await s.show(page.getByText(/^Release on hold/)); await s.wait(1200); await s.point(page.getByText('01 - Submission checklist')); await s.wait(1500); await s.mark(page.getByText(/^Release on hold/)); });
    await s.line(3, async () => { await s.unmark(); await s.show(page.getByRole('heading', { name: 'Document collection and review history' })); });
  },
  'staff-coverage': async (s, { supervisor, second }) => {
    const { page } = supervisor;
    await supervisor.go('/queue');
    await second.go('/queue');
    await s.on(supervisor);
    await s.line(0, async () => { await s.wait(2600); await s.click(page.getByLabel('Show only cases needing attention')); });
    await s.line(1, async () => {
      await s.click(page.locator('tbody[data-case-id=DEMO-001]').getByRole('link'));
      await supervisor.settled();
      await startCoverage(s, supervisor);
    });
    await s.line(2, async () => { await s.click(supervisor.button('Start coverage')); await acknowledge(s, supervisor); await supervisor.sees(/covers 1 task/); });
    await s.line(3, () => s.mark(page.getByRole('table', { name: 'Open tasks' })));
    await s.unmark();
    await s.on(second);
    await s.line(4, async () => {
      await s.click(second.page.getByRole('link', { name: 'Temporary coverage' }));
      await second.settled();
      await s.click(second.button('DEMO-001'));
      await second.sees('Selected tasks');
      await s.mark(panel(second, 'Selected tasks'));
    });
    await s.unmark();
  },
  'staff-approve': async (s, { supervisor }) => {
    const { page } = supervisor;
    await supervisor.go('/queue');
    await s.on(supervisor);
    const row = page.locator('tr[data-event-id=E01]');
    await s.line(0, async () => {
      await s.click(page.getByRole('link', { name: 'Review billing of DEMO-001' }));
      await supervisor.settled();
      await s.show(panel(supervisor, 'Billable activity'));
      await s.mark(row);
    });
    await s.line(1, async () => {
      await s.click(row.getByRole('button', { name: 'Confirm time' }));
      const form = page.getByRole('form', { name: 'Confirm E01' });
      await s.type(form.getByLabel('Source reference'), 'Call log, October 26');
      await s.click(form.getByRole('checkbox'));
      await s.click(form.locator('button[type=submit]'));
      await acknowledge(s, supervisor);
    });
    await s.line(2, async () => { await s.show(panel(supervisor, 'Billable activity')); await s.mark(row); });
    await s.unmark();
  },
  'staff-billing': async (s, { biller }) => {
    const { page } = biller;
    await biller.go('/queue');
    await s.on(biller);
    await s.line(0, async () => { await s.wait(900); await s.mark(page.locator('section.panel').first()); });
    await s.line(1, async () => {
      await s.click(page.getByRole('link', { name: 'Review billing line DEMO-LINE-001' }));
      await biller.sees('Authorized next action');
      await s.mark(panel(biller, 'Calculation'));
      await s.wait(4300);
      await s.mark(page.locator('section.panel').first());
    });
    await s.line(2, async () => { await s.unmark(); await act(s, biller, 'Validate eligibility', { 'Registered evidence': 1 }); });
    await s.line(3, () => act(s, biller, 'Review for release', { 'Registered evidence': 1 }));
    await s.line(4, () => act(s, biller, 'Record submission', { 'Registered evidence': 1, 'Submission approval': 1 }));
    await s.line(5, () => s.mark(panel(biller, 'History')));
    await s.unmark();
  },
  'staff-accounts': async (s, { admin }) => {
    const { page } = admin;
    await admin.go('/admin/accounts');
    await s.on(admin);
    const temporary = 'Harbor-Violet-Lantern-27';
    await s.line(0, async () => {
      await s.type(page.getByLabel('Username'), 'jordan.example');
      await s.type(page.getByLabel('Account ID (permanent, shown in records)'), 'COORD-JORDAN');
      await s.choose(page.getByLabel('Role'), 'coordinator');
    });
    await s.line(1, async () => {
      await s.type(page.getByLabel(/^Temporary password/), temporary);
      await s.type(page.getByLabel('Repeat the temporary password'), temporary);
      await s.click(admin.button('Create account'));
      await admin.sees('jordan.example was created.');
    });
    await s.line(2, () => s.mark(page.locator('tr[data-account="COORD-JORDAN"]')));
    await s.line(3, async () => {
      await s.click(page.getByRole('link', { name: 'Case assignments' }));
      await s.type(page.getByLabel('Exact case ID'), 'DEMO-001');
      await s.click(admin.button('Open case'));
      await page.locator('[data-access-scope=evaluation]').waitFor();
    });
    await s.line(4, () => s.mark(page.locator('[data-access-scope=evaluation]')));
    await s.unmark();
  },

  // Buyers
  'buyers-queue': async (s, { coordinator }) => {
    const { page } = coordinator;
    await coordinator.go('/queue');
    await s.on(coordinator);
    await s.line(0, async () => { await s.wait(2500); await s.mark(panel(coordinator, 'Your tasks')); });
    await s.line(1, async () => { await s.unmark(); await openCase(s, coordinator); await s.mark(panel(coordinator, 'Service status')); });
    await s.unmark();
  },
  'buyers-contact': async (s, { coordinator }) => {
    const { page } = coordinator;
    await coordinator.go(case1);
    await s.on(coordinator);
    await s.line(0, async () => {
      await s.click(coordinator.button('Document contact'));
      await s.set(page.getByLabel('Activity date and time'), localInput(-20));
      await describeContact(s, coordinator);
      await chooseParticipant(s, coordinator);
    });
    await s.line(1, () => promiseNext(s, coordinator));
    await s.line(2, async () => {
      await s.click(coordinator.button('Save confirmed contact'));
      await acknowledge(s, coordinator);
      await page.getByRole('heading', { name: 'Outstanding commitments' }).waitFor();
      await s.mark(page.getByRole('table', { name: 'Outstanding commitments' }).locator('tr', { hasText: promise }));
    });
    await s.unmark();
  },
  'buyers-firstvisit': async (s, { coordinator }) => {
    const { page } = coordinator;
    await coordinator.go(case1);
    await s.on(coordinator);
    await s.line(0, async () => { await openTask(s, coordinator, 'Confirm first visit'); await s.wait(600); await closeFirstVisit(s, coordinator); });
    await s.line(1, async () => {
      await s.click(coordinator.button('Close task with selected evidence'));
      await acknowledge(s, coordinator);
      await s.mark(page.getByRole('table', { name: /service/i }).first().locator('tr', { hasText: 'SVC-SPCH-001' }));
    });
    await s.unmark();
  },
  'buyers-evaluation': async (s, { evaluator }) => {
    const { page } = evaluator;
    await evaluator.go('/cases/DEMO-001/evaluation');
    await s.on(evaluator);
    await s.line(0, async () => {
      await s.wait(1500);
      await s.show(page.getByRole('heading', { name: 'MDE packet checklist' }));
      await s.wait(1800);
      await s.point(page.getByText('03 - EI-Hub summary report'));
    });
    await s.line(1, async () => { await s.mark(page.getByText(/^Release on hold/)); });
    await s.unmark();
  },
  'buyers-supervisor': async (s, { supervisor }) => {
    const { page } = supervisor;
    await supervisor.go('/queue');
    await s.on(supervisor);
    await s.line(0, async () => {
      await s.click(page.getByLabel('Show only cases needing attention'));
      await s.wait(700);
      await s.click(page.locator('tbody[data-case-id=DEMO-001]').getByRole('link'));
      await supervisor.settled();
      await startCoverage(s, supervisor);
      await s.click(supervisor.button('Start coverage'));
      await acknowledge(s, supervisor);
    });
    await s.line(1, () => s.mark(page.getByRole('table', { name: 'Open tasks' })));
    await s.unmark();
  },
  'buyers-billing': async (s, { biller }) => {
    const { page } = biller;
    await biller.go('/queue');
    await s.on(biller);
    await s.line(0, async () => {
      await s.click(page.getByRole('link', { name: 'Review billing line DEMO-LINE-003' }));
      await biller.sees('Calculation');
      await s.mark(page.locator('section.panel').first());
      await s.wait(2000);
      await s.mark(panel(biller, 'Calculation'));
    });
    await s.line(1, () => s.mark(panel(biller, 'History')));
    await s.line(2, async () => { await s.unmark(); await s.click(page.getByText('Supervisor decisions on this line')); await s.mark(panel(biller, 'History')); });
    await s.unmark();
  },

  // Reviewers
  'reviewers-access': async (s, { evaluator }) => {
    const { page } = evaluator;
    await evaluator.go('/queue');
    await s.on(evaluator);
    await s.line(0, async () => { await s.mark(page.locator('.account-panel')); await s.wait(3200); await s.mark(page.getByRole('table', { name: 'Evaluation cases' })); });
    await s.line(1, async () => { await s.unmark(); await evaluator.go(case1); await evaluator.alert('You do not have access to this case.'); await s.mark(page.getByRole('alert').first()); });
    await s.line(2, async () => { await s.wait(300); await evaluator.go('/admin/accounts'); await evaluator.alert('Administrator access required.'); await s.mark(page.getByRole('alert').first()); });
    await s.unmark();
  },
  'reviewers-grants': async (s, { admin }) => {
    const { page } = admin;
    await admin.go('/admin/assignments');
    await s.on(admin);
    await s.line(0, async () => {
      await s.type(page.getByLabel('Exact case ID'), 'DEMO-001');
      await s.click(admin.button('Open case'));
      await page.locator('[data-access-scope=evaluation]').waitFor();
      await s.mark(page.locator('[data-access-scope=evaluation]'));
    });
    await s.line(1);
    await s.line(2, async () => { await s.unmark(); await s.click(page.getByRole('link', { name: 'Accounts' })); await admin.settled(); await s.mark(panel(admin, 'Administrative history')); });
    await s.unmark();
  },
  'reviewers-emergency': async (s, { admin, second }) => {
    const { page } = admin;
    await admin.go('/admin/emergency');
    await second.go('/emergency');
    await s.on(admin);
    await s.line(0, async () => {
      await s.type(page.getByLabel('Case reference'), 'DEMO-001');
      await s.type(page.getByLabel('Recipient account ID'), 'DEMO-COORD-B');
      await s.type(page.getByLabel('Justification'), 'Coordinator unreachable, deadline today');
      await s.click(admin.button('Issue emergency grant'));
      await admin.button('Revoke grant').waitFor();
    });
    await s.on(second);
    await s.line(1, async () => {
      await s.click(second.button('Refresh grants'));
      await s.click(second.button('Open restricted summary'));
      await second.sees('Restricted coordination summary');
      await s.show(second.text('Restricted coordination summary').first());
    });
    await s.on(admin);
    await s.line(2, async () => { await s.click(admin.button('Revoke grant')); await s.wait(400); await s.click(admin.button('Confirm revocation')); await admin.sees('revoked'); await s.show(page.getByRole('heading', { name: 'Grant history' })); });
  },
  'reviewers-stale': async (s, { supervisor, biller }) => {
    const { page } = supervisor;
    const quick = Object.assign(Object.create(s), { record: false });
    await biller.go('/billing/lines/DEMO-LINE-001');
    await act(quick, biller, 'Validate eligibility', { 'Registered evidence': 1 });
    await act(quick, biller, 'Review for release', { 'Registered evidence': 1 });
    await act(quick, biller, 'Record submission', { 'Registered evidence': 1, 'Submission approval': 1 });
    await supervisor.go('/cases/DEMO-001/billing-review');
    const line = page.locator('tbody[data-line-id=DEMO-LINE-001]');
    await s.on(supervisor);
    await s.line(0, async () => {
      await s.mark(line);
      await s.wait(3000);
      await s.unmark();
      await s.on(biller);
      await act(s, biller, 'Record delivery', { 'Delivery reference': 'DELIVERY-01', 'Sent to': 'Synthetic payer portal' });
    });
    await s.on(supervisor);
    await s.line(1, async () => {
      await s.click(supervisor.button('Confirm remittance', line));
      await s.type(line.getByLabel('Remittance reference'), 'REMITTANCE-01');
      await s.type(line.getByLabel('Amount paid'), '38.18');
      await s.type(line.getByLabel('Source reference'), 'Synthetic remittance advice');
      await s.click(line.locator('button[type=submit]'));
      await supervisor.sees(/Nothing was saved\./);
    });
    await s.line(2, () => s.mark(page.getByText(/Nothing was saved\./).first()));
    await s.unmark();
    await acknowledge(s, supervisor, /was not saved\.$/);
  },
  'reviewers-recovery': async (s, { coordinator }) => {
    const { page } = coordinator;
    const text = 'Agency confirmed that it is still looking for a therapist.';
    await coordinator.go(case1);
    await s.on(coordinator);
    await s.line(0, async () => {
      await s.click(coordinator.button('Document contact'));
      await s.set(page.getByLabel('Activity date and time'), localInput(-5));
      await s.type(page.getByLabel('Fact 1'), text);
      // The service stores the save, but its answer never arrives.
      await page.route('**/api/workspace/recovery/execute', async route => { await route.fetch(); await route.abort('connectionreset'); }, { times: 1 });
      await s.click(coordinator.button('Save confirmed contact'));
      await coordinator.sees('Submission recovery');
    });
    await s.line(1, async () => {
      await s.wait(1200);
      await s.point(page.getByText('Submission recovery').first());
      await page.reload();
      await coordinator.settled();
      await acknowledge(s, coordinator);
    });
    await s.line(2, async () => { await page.getByRole('heading', { name: 'Latest contacts' }).waitFor(); await s.mark(page.getByRole('table', { name: 'Latest contacts' }).locator('tr', { hasText: text })); });
    await s.unmark();
  },
  'reviewers-correction': async (s, { coordinator }) => {
    const { page } = coordinator;
    const quick = Object.assign(Object.create(s), { record: false });
    const text = 'Agency offered one weekly visit. The plan needs two.';
    await coordinator.go(case1);
    await coordinator.button('Document contact').click();
    await page.getByLabel('Activity type').selectOption({ label: 'Staffing phone call' });
    await page.getByLabel('Activity date and time').fill(localInput(-40));
    await page.getByLabel('Start time (if known)').fill(localInput(-40));
    await page.getByLabel('End time (if known)').fill(localInput(-31));
    await page.getByLabel('Fact 1').fill(text);
    await coordinator.button('Save confirmed contact').click();
    await acknowledge(quick, coordinator);
    await page.getByRole('heading', { name: 'Case history' }).waitFor();
    const history = panel(coordinator, 'Case history');
    await s.on(coordinator);
    await s.line(0, async () => {
      await s.click(history.locator('tr', { hasText: text }).first().getByRole('button', { name: /^Record details/ }));
      await s.click(history.locator('tr', { hasText: text }).first().getByRole('button', { name: 'Correct PAPONE note' }));
      await s.click(page.getByLabel('Correct the start or end time'));
      await s.set(page.getByLabel('Corrected end time'), `${localInput(-32)}:00`);
      await s.type(page.getByLabel('Reason for the time correction'), 'Call ended one minute earlier');
    });
    await s.line(1, async () => {
      await s.click(coordinator.button('Save linked correction'));
      await acknowledge(s, coordinator);
      await history.waitFor();
      await s.click(history.locator('tr', { hasText: text }).first().getByRole('button', { name: /^Record details/ }));
      await s.show(history.locator('tr', { hasText: text }).first());
      await s.wait(600);
    });
  },
  'reviewers-ai': async (s, { coordinator }) => {
    const { page } = coordinator;
    await coordinator.go(case1);
    await s.on(coordinator);
    await s.line(0, async () => {
      await s.mark(page.locator('.agency-context'));
      await s.wait(2200);
      await s.unmark();
      await s.click(page.getByRole('link', { name: 'Drafting availability' }));
      await page.getByRole('heading', { name: 'AI is OFF' }).waitFor();
      await s.mark(page.getByRole('heading', { name: 'AI is OFF' }).locator('xpath=..'));
    });
    await s.unmark();
  }
};
