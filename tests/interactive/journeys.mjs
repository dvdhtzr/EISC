// The complete interactive walkthrough. Invoke-InteractiveAcceptance.ps1
// prepares disposable synthetic databases and starts this once per part.
import assert from 'node:assert/strict';
import { createHash, randomBytes } from 'node:crypto';
import { existsSync, mkdirSync, readFileSync, writeFileSync } from 'node:fs';
import { join } from 'node:path';
import { Api, Run, localInput, setting, sql } from './harness.mjs';

const part = process.argv[2];
const port = setting('EISC_INTERACTIVE_PORT');
const work = setting('EISC_INTERACTIVE_DIRECTORY');
const temporary = () => `Temp-${randomBytes(12).toString('hex')}`;
const refused = (status, path) => new RegExp(`status of ${status} .*${path}`);
const unreachable = /ERR_(CONNECTION_REFUSED|CONNECTION_RESET|EMPTY_RESPONSE|CONNECTION_CLOSED|SOCKET_NOT_CONNECTED)/;

async function signedIn(run) {
  const account = username => ({ username, password: `Pass-${randomBytes(12).toString('hex')}` });
  const admin = await run.person('administrator', {
    username: 'm16-admin', password: setting('EISC_INTERACTIVE_ADMIN_PASSWORD'),
    secret: Buffer.from(setting('EISC_INTERACTIVE_ADMIN_SECRET'), 'base64')
  });

  await run.check('sign-in: wrong password, wrong code, then success by keyboard', async () => {
    const { page } = admin;
    await admin.go('/queue');
    await admin.accessible('sign-in');
    await page.getByLabel('Username').fill('m16-admin');
    await page.getByLabel('Password').fill('not the right password');
    await admin.expecting(refused(401, '/api/auth/password'), () => admin.button('Continue').click());
    await admin.alert('Sign-in failed.');
    await page.getByLabel('Password').fill(admin.password);
    await admin.button('Continue').click();
    await page.getByLabel('Verification code').fill('000000');
    await admin.expecting(refused(401, '/api/auth/mfa'), () => admin.button('Verify and sign in').click());
    await admin.alert('Verification failed or expired.');
    await admin.accessible('sign-in error');

    await page.getByLabel('Username').focus();
    await page.keyboard.press('ControlOrMeta+A');
    await page.keyboard.type(admin.username);
    await page.keyboard.press('Tab');
    await page.keyboard.type(admin.password);
    await page.keyboard.press('Enter');
    await page.getByLabel('Verification code').waitFor();
    await page.keyboard.type(await admin.code());
    await page.keyboard.press('Enter');
    await admin.button('Sign out').waitFor();
    await admin.settled();

    await page.reload();
    await admin.settled();
    await page.keyboard.press('Tab');
    assert.equal(await page.evaluate(() => document.activeElement.textContent), 'Skip to content');
    await page.keyboard.press('Enter');
    assert.equal(await page.evaluate(() => document.activeElement.id), 'main-content');
  });

  // The seeded people keep their accounts, but sign in for real from here on.
  // The demo coordinator has every role. Here each person has only their own.
  sql(`SELECT set_config('eisc.agency_id','AGY-A',false);
    UPDATE user_account SET roles=ARRAY['coordinator'] WHERE id='OSC-001';`);
  const people = {
    coordinator: { id: 'OSC-001', ...account(sql("SELECT username FROM user_account WHERE id='OSC-001'")) },
    supervisor: { id: 'DEMO-REVIEWER', ...account('demo-reviewer') },
    biller: { id: 'DEMO-BILLER', ...account('demo-biller') },
    second: { id: 'DEMO-COORD-B', ...account('demo-coordinator-b') }
  };
  const passwords = {};

  await run.check('administrator: create an account and reset four', async () => {
    const { page } = admin;
    await page.getByRole('link', { name: 'Accounts' }).click();
    await admin.settled();
    await admin.accessible('accounts');
    const evaluator = { id: 'M16-EVAL', ...account('m16-evaluator') };
    people.evaluator = evaluator;
    passwords.evaluator = temporary();
    await page.getByLabel('Username').fill(evaluator.username);
    await page.getByLabel('Account ID (permanent, shown in records)').fill(evaluator.id);
    await page.getByLabel('Role').selectOption('evaluator');
    await page.getByLabel(/^Temporary password/).fill(passwords.evaluator);
    await page.getByLabel('Repeat the temporary password').fill('something else entirely');
    await admin.button('Create account').click();
    await admin.alert('do not match');
    await page.getByLabel(/^Temporary password/).fill(passwords.evaluator);
    await page.getByLabel('Repeat the temporary password').fill(passwords.evaluator);
    await admin.button('Create account').click();
    await admin.sees('m16-evaluator was created.');

    const created = page.locator(`tr[data-account="${evaluator.id}"]`);
    await admin.sees('Identity not verified', created);
    await admin.button('Verify identity', created).click();
    await admin.accessible('identity check form');
    await page.getByLabel('What you checked, and when').fill('Synthetic photo ID, seen in person');
    await admin.button('Confirm: verify identity').click();
    await admin.sees('The identity of m16-evaluator is verified.');
    await admin.sees('Identity verified by M16-ADMIN', created);

    for (const role of ['coordinator', 'supervisor', 'biller', 'second']) {
      const person = people[role];
      passwords[role] = temporary();
      const row = page.locator(`tr[data-account="${person.id}"]`);
      await row.getByRole('button', { name: /^(Reset credentials|New temporary password)$/ }).click();
      if (role === 'coordinator') await admin.accessible('account reset form');
      await page.locator('#reset-temporary').fill(passwords[role]);
      await page.locator('#reset-repeat').fill(passwords[role]);
      await page.getByRole('button', { name: /^Confirm:/ }).click();
      await admin.sees(`${person.username} was reset.`);
    }
    await admin.screenshot('administrator-accounts');
  });

  for (const role of Object.keys(people)) {
    await run.check(`${role}: set up the account and sign in`, async () => {
      people[role] = await run.person(role, people[role]);
      await people[role].setUp(passwords[role]);
      await people[role].signIn();
    });
  }
  const { coordinator, supervisor, biller, second, evaluator } = people;

  await run.check('administrator: grant and end case assignments', async () => {
    const { page } = admin;
    await page.getByRole('link', { name: 'Case assignments' }).click();
    await page.getByLabel('Exact case ID').fill('NO-SUCH-CASE');
    await admin.expecting(refused(403, '/assignments'), () => admin.button('Open case').click());
    await admin.alert('This case is not available.');
    await page.getByLabel('Exact case ID').fill('DEMO-001');
    await admin.button('Open case').click();
    const coverage = page.locator('[data-access-scope=coordination_assignment]');
    await coverage.getByLabel('Supervisor').selectOption('DEMO-REVIEWER');
    await admin.button('Grant access', coverage).click();
    await admin.sees('Access granted to DEMO-REVIEWER.');
    await admin.accessible('case assignments');
    // Access that is no longer needed can be ended, and the page says so.
    const billing = page.locator('[data-access-scope=billing]');
    const former = billing.locator('div', { hasText: 'OSC-001' }).filter({ has: admin.button('End access') }).last();
    await admin.button('End access', former).click();
    await admin.button('Confirm: end access', billing).click();
    await admin.sees('Access ended for OSC-001.');
  });

  await run.check('coordinator: queue, case and a contact with a next action', async () => {
    const { page } = coordinator;
    await coordinator.sees('Coordination attention');
    await coordinator.accessible('coordinator queue');
    await coordinator.screenshot('coordinator-queue');
    const link = page.getByRole('link', { name: /^Open case DEMO-001/ }).first();
    await link.focus();
    await page.keyboard.press('Enter');
    await page.getByRole('heading', { name: 'Outstanding commitments' }).waitFor();
    await coordinator.settled();
    await coordinator.accessible('coordinator case');
    await coordinator.screenshot('coordinator-case');

    await coordinator.button('Document contact').click();
    await coordinator.accessible('contact form');
    await page.getByLabel('Activity date and time').fill(localInput(60));
    await page.getByLabel('Fact 1').fill('Synthetic interactive acceptance contact.');
    await coordinator.button('Save confirmed contact').click();
    await coordinator.alert('Activity times cannot be in the future.');
    await page.getByLabel('Activity date and time').fill(localInput(-20));
    await page.getByLabel('What have you agreed to do?').fill('Send the synthetic checklist');
    await page.locator('#commitment-due').fill(localInput(24 * 60));
    await coordinator.button('Save confirmed contact').click();
    await coordinator.acknowledge();
    await page.reload();
    await coordinator.settled();
    await coordinator.sees('Send the synthetic checklist');
    assert.equal(await contacts('Synthetic interactive acceptance contact.'), 1);
  });

  await run.check('coordinator: complete the next action', async () => {
    const { page } = coordinator;
    await openTask(coordinator, 'Send the synthetic checklist');
    await page.getByLabel('Confirmed outcome').fill('Synthetic checklist sent.');
    await page.getByLabel('Activity date and time').fill(localInput(-1));
    await coordinator.button('Save completion evidence').click();
    await coordinator.acknowledge();
    await page.locator('#closing-evidence').selectOption({ index: 1 });
    await coordinator.accessible('task completion');
    await coordinator.button('Close task with selected evidence').click();
    await coordinator.acknowledge();
    assert.equal(sql("SELECT count(*) FROM task WHERE kind='coordinator_followup' AND status='closed' AND owner_id='OSC-001' AND created_at>now()-interval '1 hour'"), '1');
  });

  await run.check('coordinator: record service-start dates and open a first-visit task', async () => {
    const { page } = coordinator;
    await coordinator.button('Open staffing work for SVC-DEMO-OT').click();
    const service = page.locator('#service-SVC-DEMO-OT');
    await coordinator.button('Record timing evidence', service).click();
    await service.getByLabel('Reported parent signature date').fill('2026-10-12');
    await service.getByLabel('Reported written consent date').fill('2026-10-12');
    await service.getByLabel('Reported projected initiation date').fill('2026-10-26');
    await service.getByLabel('Device applicability').selectOption('ordinary');
    await service.getByLabel('Reported source reference').fill('Synthetic plan');
    await service.getByLabel(/^Report occurrence/).fill(new Date(Date.now() - 60000).toISOString());
    await service.getByLabel('Actual reported timing facts').fill('Synthetic service-start dates.');
    await service.getByLabel(/^I confirm these are reported facts/).check();
    await coordinator.accessible('staffing work');
    await coordinator.button('Save timing report', service).click();
    await coordinator.acknowledge();
    await coordinator.button('Open first-visit task for SVC-DEMO-OT').click();
    await coordinator.acknowledge();
    assert.equal(sql("SELECT count(*) FROM task WHERE kind='confirm_first_visit' AND service_id='SVC-DEMO-OT'"), '1');
  });

  await run.check('coordinator: an interrupted save is recovered once', async () => {
    const { page } = coordinator;
    const text = 'Synthetic contact with a lost answer.';
    await coordinator.go('/cases/DEMO-001/coordinator');
    await coordinator.button('Document contact').click();
    await page.getByLabel('Activity date and time').fill(localInput(-5));
    await page.getByLabel('Fact 1').fill(text);
    // The service receives and stores the save, but its answer never arrives.
    await page.route('**/api/workspace/recovery/execute', async route => {
      await route.fetch();
      await route.abort('connectionreset');
    }, { times: 1 });
    await coordinator.expecting(/ERR_CONNECTION_RESET/, () => coordinator.button('Save confirmed contact').click());
    await coordinator.sees('Submission recovery');
    await coordinator.accessible('submission recovery');
    await page.reload();
    await coordinator.settled();
    await coordinator.acknowledge();
    await page.reload();
    await coordinator.settled();
    assert.equal(await contacts(text), 1);

    // The other case: the request never reached the service.
    await coordinator.button('Document contact').click();
    await page.getByLabel('Activity date and time').fill(localInput(-4));
    await page.getByLabel('Fact 1').fill('Synthetic contact sent twice.');
    await page.getByLabel('What have you agreed to do?').fill('Call the synthetic family again');
    await page.locator('#commitment-due').fill(localInput(48 * 60));
    await page.route('**/api/workspace/recovery/execute', route => route.abort('connectionreset'), { times: 1 });
    await coordinator.expecting(/ERR_CONNECTION_RESET/, () => coordinator.button('Save confirmed contact').click());
    await coordinator.sees('has not yet been executed');
    assert.equal(await contacts('Synthetic contact sent twice.'), 0);
    await coordinator.button('Execute saved submission').click();
    await coordinator.acknowledge();
    assert.equal(await contacts('Synthetic contact sent twice.'), 1);
  });

  await run.check('supervisor: start and end temporary coverage', async () => {
    const { page } = supervisor;
    await supervisor.go('/queue');
    await supervisor.sees('Operational attention');
    await page.getByLabel('Show only cases needing attention').uncheck();
    await supervisor.accessible('supervision queue');
    await supervisor.screenshot('supervisor-queue');
    await page.locator('tbody[data-case-id=DEMO-001]').getByRole('link').click();
    await supervisor.settled();
    await supervisor.accessible('coverage and reassignment');
    const form = page.locator('form').filter({ has: supervisor.button('Start coverage') });
    await form.getByRole('combobox', { name: 'Coordinator' }).selectOption('DEMO-COORD-B');
    await form.getByLabel('Coverage ends').fill(localInput(120));
    await form.getByLabel('Reason').fill('Synthetic absence');
    await supervisor.button('Start coverage', form).click();
    await supervisor.acknowledge();
    await supervisor.sees('covers 1 task');

    await second.page.getByRole('link', { name: 'Temporary coverage' }).click();
    await second.settled();
    await second.button('DEMO-001').click();
    await second.sees('Selected tasks');
    await second.accessible('temporary coverage');

    await supervisor.button('End coverage').click();
    await supervisor.button('Confirm: end coverage now').click();
    await supervisor.acknowledge();
    await second.page.reload();
    await second.sees('You cover no case at the moment.');
  });

  await run.check('evaluator: queue, evaluation and refused pages', async () => {
    const { page } = evaluator;
    await evaluator.go('/queue');
    await evaluator.sees('No active evaluation assignments.');

    await admin.go('/admin/assignments');
    await admin.page.getByLabel('Exact case ID').fill('DEMO-001');
    await admin.button('Open case').click();
    const access = admin.page.locator('[data-access-scope=evaluation]');
    await access.getByLabel('Evaluator').selectOption('M16-EVAL');
    await admin.button('Grant access', access).click();
    await admin.sees('Access granted to M16-EVAL.');
    await admin.accessible('evaluation access');

    await evaluator.button('Refresh').click();
    await page.getByRole('link', { name: 'Open evaluation DEMO-001' }).waitFor();
    await evaluator.accessible('evaluation queue');
    await page.getByRole('link', { name: 'Open evaluation DEMO-001' }).click();
    await page.getByRole('heading', { name: 'Evaluation pathway' }).waitFor();
    await evaluator.accessible('evaluation');
    await evaluator.screenshot('evaluator-evaluation');
    await page.reload();
    await page.getByRole('heading', { name: 'Evaluation pathway' }).waitFor();
    await evaluator.expecting(refused(403, '/coordinator'), () => evaluator.go('/cases/DEMO-001/coordinator'));
    await evaluator.alert('You do not have access to this case.');
    await evaluator.accessible('refused case');
    await evaluator.go('/admin/accounts');
    await evaluator.alert('Administrator access required.');
  });

  await run.check('release checks: a failed check and its repeat, the filing limit, and relief saved once', async () => {
    await supervisor.go('/queue');
    await supervisor.page.getByRole('link', { name: 'Review billing of DEMO-001' }).click();
    await supervisor.settled();
    const row = supervisor.page.locator('tbody[data-line-id=DEMO-LINE-001]');
    const check = async (result, reason) => {
      await supervisor.button('Record a check', row).click();
      await row.getByRole('combobox', { name: /^Check/ }).selectOption('notes');
      await row.getByLabel(result, { exact: true }).check();
      await row.getByLabel('Source reference').fill('Synthetic note review');
      if (reason) await row.getByLabel('Reason').fill(reason);
      await supervisor.accessible(`check ${result}`);
      await row.locator('button[type=submit]').click();
      await supervisor.acknowledge();
    };
    await check('Failed', 'Synthetic: the outcome of the call is missing');
    await row.getByText('The counted notes are complete: failed').waitFor();
    await check('Passed');
    await row.getByText('The counted notes are complete: passed').waitFor();
    await biller.go('/billing/lines/DEMO-LINE-001');
    await biller.sees('Before release');
    await biller.sees('No filing limit is approved for this day.');

    // A new filing limit starts at 90 days, and 30 after relief.
    await admin.go('/policy-values');
    await admin.page.getByRole('button', { name: 'Propose a value for Claim filing limit' }).click();
    assert.equal(await admin.page.getByLabel('Days after the service day').inputValue(), '90');
    assert.equal(await admin.page.getByLabel('Days after the acknowledgment of relief').inputValue(), '30');
    await admin.accessible('filing limit form');
    await admin.button('Cancel').click();

    // An invented limit of 30 days, so that the day of DEMO-LINE-004 is past it.
    sql(`SELECT set_config('eisc.agency_id','AGY-A',false);
      INSERT INTO policy_rule(agency_id,id,jurisdiction,activity,source_doc_id,section,effective_from,effective_to,
        rule_json,version,created_by,created_at)
      VALUES('AGY-A','M16-FILING','NYC','claim_filing_limit','Synthetic payer manual','Timely filing','2026-11-10',
        '2026-11-10','{"calendar_days":30,"relief_days":30}',1,'DEMO-REVIEWER',now());`);
    const { page } = biller;
    await biller.go('/billing/lines/DEMO-LINE-004');
    await biller.sees('The filing limit has passed.');
    await page.getByLabel('Documentation of the reason for filing late').fill('Synthetic: the payer portal was down');
    await page.getByLabel('Notice sent to the fiscal agent on').fill('2026-12-15');
    await page.getByLabel('Written acknowledgment received on').fill('2026-12-18');
    await page.getByLabel('Reference of the written acknowledgment').fill('Synthetic acknowledgment 1');
    await biller.accessible('filing relief');
    const count = () => sql('SELECT count(*) FROM billing_filing_relief');
    await page.route('**/api/workspace/billing/filing-relief', async route => {
      await route.fetch();
      await route.abort('connectionreset');
    }, { times: 1 });
    await biller.expecting(/ERR_CONNECTION_RESET/, () => biller.button('Record relief').click());
    await biller.alert('The outcome is uncertain.');
    await biller.button('Record relief').click();
    await biller.sees('Relief recorded by DEMO-BILLER');
    assert.equal(count(), '1');
    await biller.sees('Filing limit 2026-12-10. After relief: 2027-01-17');
    await biller.accessible('relief recorded');
    await biller.screenshot('biller-filing-relief');
  });

  await run.check('payer outcomes: a denial with its codes, lost answer saved once, route review and correction', async () => {
    const { page } = biller;
    const count = () => sql('SELECT count(*) FROM billing_payer_outcome');
    await biller.go('/billing/lines/DEMO-LINE-002');
    await biller.sees('No decision of the payer is recorded.');
    await page.getByLabel(/^Decision on delivery/).selectOption('denied');
    await page.getByLabel('Decided on').fill('2026-11-05');
    await page.getByLabel("Reference of the payer's notice").fill('Synthetic denial notice 002');
    await page.getByLabel('Code 1').fill('N30');
    await page.getByLabel('Wording 1').fill('Patient ineligible for this service.');
    await page.getByLabel('Who must supply what is missing').selectOption('coordinator');
    await page.getByLabel('What is missing', { exact: true }).fill('Coverage for the service day');
    await biller.accessible('payer decision');
    await page.route('**/api/workspace/billing/payer-outcomes', async route => {
      await route.fetch();
      await route.abort('connectionreset');
    }, { times: 1 });
    await biller.expecting(/ERR_CONNECTION_RESET/, () => biller.button('Record the decision').click());
    await biller.alert('The outcome is uncertain.');
    await biller.button('Record the decision').click();
    await biller.sees('Denied was recorded.');
    assert.equal(count(), '1');
    await biller.sees('N30: Patient ineligible for this service.');
    await biller.sees('The claim is not delivered again until the correction is recorded.');

    // A supervisor moves the day to municipal escrow, naming the denial.
    await supervisor.go('/queue');
    await supervisor.page.getByRole('link', { name: 'Review billing of DEMO-001' }).click();
    await supervisor.settled();
    const row = supervisor.page.locator('tbody[data-line-id=DEMO-LINE-002]');
    await row.getByText('Payer: denied N30').waitFor();
    await supervisor.button('Review the route', row).click();
    await row.getByLabel('Source reference').fill('Synthetic denial notice 002');
    await row.getByLabel('Reason').fill('Synthetic: the child has no Medicaid coverage on this day');
    await row.getByLabel('The Medicaid denial moves this day to municipal escrow.').check();
    await supervisor.accessible('route review');
    await row.locator('button[type=submit]').click();
    await supervisor.acknowledge();

    await page.reload();
    await biller.settled();
    await biller.sees('A supervisor moved this day to municipal escrow after the denial');
    await page.getByLabel('What was corrected').fill('Sent to municipal escrow after the route review');
    await page.getByLabel('Corrected on').fill('2026-11-06');
    await page.getByLabel('Reference of the correction').fill('Synthetic escrow file 002');
    await biller.accessible('correction');
    await biller.button('Record the correction').click();
    await biller.sees('The correction is recorded. The claim can be delivered again.');
    assert.equal(count(), '2');
    await biller.screenshot('biller-payer-outcomes');
  });

  await run.check('billing: submit, deliver, refuse an outdated decision, pay and reconcile', async () => {
    const { page } = biller;
    await biller.go('/queue');
    await biller.sees('Billing lines');
    await biller.accessible('billing queue');
    await biller.screenshot('biller-queue');
    await page.getByRole('link', { name: 'Review billing line DEMO-LINE-001' }).click();
    await biller.sees('Authorized next action');
    await biller.accessible('billing line');

    const act = async (action, fill = {}) => {
      await page.getByRole('combobox', { name: 'Action', exact: true }).selectOption({ label: action });
      for (const [label, value] of Object.entries(fill)) {
        if (typeof value === 'number')
          await page.getByRole('combobox', { name: label, exact: true }).selectOption({ index: value });
        else await page.getByRole('textbox', { name: label, exact: true }).fill(value);
      }
      await biller.button(action).click();
      await biller.acknowledge();
      await biller.sees('Authorized next action');
    };
    await act('Validate eligibility', { 'Registered evidence': 1 });
    await act('Review for release', { 'Registered evidence': 1 });
    await act('Record submission', { 'Registered evidence': 1, 'Submission approval': 1 });
    await supervisor.go('/queue');
    await supervisor.page.getByRole('link', { name: 'Review billing of DEMO-001' }).click();
    await supervisor.settled();
    await act('Record delivery', { 'Delivery reference': 'M16-DELIVERY', 'Sent to': 'Synthetic payer portal' });
    await act('Record delivery', { 'Receipt reference': 'M16-RECEIPT' });

    const line = supervisor.page.locator('tbody[data-line-id=DEMO-LINE-001]');
    const confirmRemittance = async () => {
      await supervisor.button('Confirm remittance', line).click();
      await line.getByLabel('Remittance reference').fill('M16-REMITTANCE');
      await line.getByLabel('Amount paid').fill('38.18');
      await line.getByLabel(/^Amount allowed/).fill('38.18');
      await line.getByLabel('Source reference').fill('Synthetic remittance advice');
      await supervisor.accessible('billing review');
      await line.locator('button[type=submit]').click();
    };
    // The page is older than the deliveries, so nothing may be saved from it.
    await supervisor.expecting(refused(409, '/recovery/execute'), confirmRemittance);
    await supervisor.sees(/Nothing was saved\. The billing line changed/);
    await supervisor.accessible('refused save');
    await supervisor.screenshot('supervisor-refused-save');
    await supervisor.acknowledge(/was not saved\.$/);
    await supervisor.button('Refresh').click();
    await line.locator('form').waitFor({ state: 'detached' });
    await supervisor.settled();
    await confirmRemittance();
    await supervisor.acknowledge();

    await biller.button('Refresh workspace').click();
    await biller.settled();
    await act('Post payment', { 'Registered evidence': 1 });
    await act('Reconcile');
    await page.reload();
    await biller.sees(/^Reconciled$/);
  });

  await run.check('deposits: a deposit $5 below its remittance, lost answer saved once, stays unmatched', async () => {
    const { page } = biller;
    const count = table => sql(`SELECT count(*) FROM ${table}`);
    const route = sql(`SELECT authority->>'route' FROM billing_submission_authority
      WHERE line_id='DEMO-LINE-001' ORDER BY revision DESC LIMIT 1`);
    await page.getByRole('link', { name: 'Deposits' }).click();
    await biller.sees('Confirmed remittances without a deposit');
    await biller.accessible('deposits');
    await biller.button('Add a deposit').click();
    await page.getByLabel('Deposited on').fill('2026-11-20');
    await page.getByLabel('Amount').fill('33.18');
    await page.getByLabel('Route').selectOption(route);
    await page.getByLabel('Bank reference').fill('SYN-BANK-DEMO-1');
    await biller.accessible('deposit form');
    await page.route('**/api/workspace/billing/deposits', async request => {
      if (request.request().method() !== 'POST') return request.continue();
      await request.fetch();
      await request.abort('connectionreset');
    }, { times: 1 });
    await biller.expecting(/ERR_CONNECTION_RESET/, () => biller.button('Record the deposit').click());
    await biller.alert('The outcome is uncertain. Choose Record the deposit again.');
    await biller.button('Record the deposit').click();
    await biller.sees('Deposit SYN-BANK-DEMO-1 is recorded and still unmatched by $33.18.');
    assert.equal(count('billing_deposit'), '1');

    await biller.button('Match remittances to SYN-BANK-DEMO-1').click();
    await page.getByLabel(/\$38\.18, M16-REMITTANCE/).check();
    await biller.accessible('match form');
    await biller.button('Match the remittances').click();
    await biller.sees('Deposit SYN-BANK-DEMO-1 is recorded and still unmatched by $5.00.');
    await biller.sees('Unmatched: $5.00 below its remittances');
    assert.equal(count('billing_deposit_match'), '1');
    await biller.screenshot('biller-deposits');

    await page.getByRole('link', { name: 'DEMO-LINE-001', exact: true }).click();
    await biller.sees('Allowed by the payer');
    await biller.sees('$38.18 in deposit SYN-BANK-DEMO-1 of 2026-11-20, still unmatched.');
    await biller.accessible('line money');
  });

  await run.check('sibling time: one 20-minute call about two siblings, split once and never counted twice', async () => {
    const { page } = supervisor;
    // An invented sibling of the DEMO-001 child, and one call about both children, recorded in each case.
    sql(`SELECT set_config('eisc.agency_id','AGY-A',false);
      INSERT INTO person(agency_id,id,kind,verified_identity,display_name,birth_date,created_by,created_at)
      VALUES('AGY-A','DEMO-SIB-CHILD','child',true,'Synthetic Sibling','2025-03-01','DEMO-SEED',now());
      INSERT INTO "case" SELECT (jsonb_populate_record(c,jsonb_build_object('id','DEMO-SIB','child_id','DEMO-SIB-CHILD',
        'ei_number','DEMO-SIB-EI'))).* FROM "case" c WHERE c.id='DEMO-001';
      INSERT INTO plan SELECT (jsonb_populate_record(p,jsonb_build_object('id','IFSP-DEMO-SIB','case_id','DEMO-SIB'))).*
        FROM plan p WHERE p.id='IFSP-001' ORDER BY version DESC LIMIT 1;
      INSERT INTO service SELECT (jsonb_populate_record(v,jsonb_build_object('id','SVC-DEMO-SIB-SC','case_id','DEMO-SIB',
        'plan_id','IFSP-DEMO-SIB','authorization_id',NULL,'authorization_version',NULL))).* FROM service v WHERE v.id='SVC-DEMO-SC';
      INSERT INTO "authorization" SELECT (jsonb_populate_record(z,jsonb_build_object('id','AUTH-DEMO-SIB-SC',
        'service_id','SVC-DEMO-SIB-SC'))).* FROM "authorization" z WHERE z.id='AUTH-DEMO-SC';
      UPDATE service SET authorization_id='AUTH-DEMO-SIB-SC',authorization_version=1 WHERE id='SVC-DEMO-SIB-SC';
      INSERT INTO assignment(agency_id,id,case_id,agency_user_id,role,scope,"start",approver_id,created_by,created_at)
      VALUES('AGY-A','DEMO-SIB-REVIEW','DEMO-SIB','DEMO-REVIEWER','supervisor','billing_review',now()-interval '1 day',
        'DEMO-REVIEWER','DEMO-SEED',now()-interval '1 day');
      INSERT INTO event(agency_id,id,case_id,kind,author_id,channel,start_ts,end_ts,confirmed_facts,source_blob_id,
        bt_effective_at,st_known_at,created_by,created_at)
      SELECT 'AGY-A','DEMO-SIB-CALL-'||c,'DEMO-'||c,'service_coordination','OSC-001','live_phone',
        timestamptz '2026-11-04T14:00:00Z',timestamptz '2026-11-04T14:20:00Z',
        '[{"id":"F1","text":"Synthetic call about both siblings.","attributedTo":"osc"}]'::jsonb,
        'BLOB-DEMO-BILLING',timestamptz '2026-11-04T14:00:00Z',now(),'DEMO-SEED',now()
      FROM (VALUES ('001'),('SIB')) v(c);`);
    const shares = () => sql(`SELECT count(*) FROM revenue_evidence WHERE kind='allocation' AND payload ? 'groupId'`);

    await supervisor.go('/cases/DEMO-001/billing-review');
    await supervisor.settled();
    const row = page.locator('tr[data-event-id=DEMO-SIB-CALL-001]');
    await row.getByText('Also recorded for DEMO-SIB').waitFor();
    await supervisor.button('Split between the children', row).click();
    const form = page.getByRole('form', { name: 'Split DEMO-SIB-CALL-001' });
    assert.equal(await form.getByLabel('This case, DEMO-001').inputValue(), '10');
    assert.equal(await form.getByLabel("Sibling's case, DEMO-SIB").inputValue(), '10');
    await form.getByLabel('This case, DEMO-001').fill('11');
    await supervisor.sees('The minutes add up to 21, not 20.');
    await form.getByLabel('This case, DEMO-001').fill('10');
    await form.getByLabel('Source reference').fill('Synthetic call log about both siblings');
    await form.getByRole('checkbox').check();
    await supervisor.accessible('sibling split');
    // The service stores the split, but its answer never arrives.
    await page.route('**/api/workspace/recovery/execute', async route => {
      await route.fetch();
      await route.abort('connectionreset');
    }, { times: 1 });
    await supervisor.expecting(/ERR_CONNECTION_RESET/, () => form.locator('button[type=submit]').click());
    await supervisor.sees('Submission recovery');
    await page.reload();
    await supervisor.settled();
    await supervisor.acknowledge();
    await page.reload();
    await supervisor.settled();
    assert.equal(shares(), '2');
    await row.getByText('Confirmed: 10 of 20 minutes for this child').waitFor();
    await supervisor.screenshot('supervisor-sibling-split');

    await supervisor.go('/cases/DEMO-SIB/billing-review');
    await supervisor.settled();
    await page.locator('tr[data-event-id=DEMO-SIB-CALL-SIB]')
      .getByText('Confirmed: 10 of 20 minutes for this child').waitFor();
    await supervisor.accessible('sibling review');
  });

  await run.check('reviewer export: refused, granted, prepared, opened and downloaded', async () => {
    const { page } = supervisor;
    await supervisor.expecting(refused(403, '/exports'), () => supervisor.go('/cases/DEMO-001/exports'));
    await supervisor.alert('You do not have the reviewer export assignment');
    await admin.go('/admin/assignments');
    await admin.page.getByLabel('Exact case ID').fill('DEMO-001');
    await admin.button('Open case').click();
    const access = admin.page.locator('[data-access-scope=audit_export]');
    await access.getByLabel('Supervisor').selectOption('DEMO-REVIEWER');
    await admin.button('Grant access', access).click();
    await admin.sees('Access granted to DEMO-REVIEWER.');

    await supervisor.go('/queue');
    await page.getByRole('link', { name: 'Reviewer exports of DEMO-001' }).click();
    await supervisor.settled();
    await prepareExport(supervisor, 'Payer audit', 'Synthetic payer');
    await checkExport(supervisor);
    await supervisor.accessible('reviewer export');
    await supervisor.screenshot('supervisor-reviewer-export');
  });

  await run.check('policy values: propose, lose the answer, save once, and approve as someone else', async () => {
    const { page } = admin;
    const count = table => sql(`SELECT count(*) FROM ${table}`);
    await page.getByRole('link', { name: 'Policy values' }).click();
    await admin.sees('No proposals are waiting.');
    await admin.accessible('policy values');
    for (const kind of ['Transition dates', 'Service coordination billing rules']) {
      await page.getByRole('button', { name: `Propose a change to ${kind}` }).click();
      await admin.accessible(`${kind} form`);
      await admin.button('Cancel').click();
    }
    // Rates for evaluations and visits, and the modifier, which starts at 4% and never covers coordination.
    for (const kind of ['Evaluation rates', 'Visit rates', 'Rate modifier by ZIP code']) {
      await page.getByRole('button', { name: `Propose a value for ${kind}` }).click();
      await admin.accessible(`${kind} form`);
      if (kind === 'Rate modifier by ZIP code') {
        assert.equal(await page.getByLabel('Percent added').inputValue(), '4');
        assert.equal(await page.getByRole('checkbox', { name: 'Service coordination' }).count(), 0);
        assert.equal(await page.getByRole('checkbox', { name: 'Telehealth' }).count(), 0);
      }
      await admin.button('Cancel').click();
    }
    await page.getByRole('button', { name: 'Propose a change to Service coordination rate' }).click();
    await page.getByLabel('Dollars for each unit').fill('21.50');
    await page.getByLabel('Source document').fill('Synthetic rate letter');
    await page.getByLabel('Page or section').fill('Page 1');
    await page.getByLabel('Applies from').fill('2027-07-01');
    await page.getByLabel('Kind of value').selectOption('invented');
    await admin.accessible('rate form');
    const rules = count('policy_rule');
    await page.route('**/api/workspace/policy-values/proposals', async route => {
      await route.fetch();
      await route.abort('connectionreset');
    }, { times: 1 });
    await admin.expecting(/ERR_CONNECTION_RESET/, () => admin.button('Send for approval').click());
    await admin.alert('The outcome is uncertain.');
    await admin.button('Send for approval').click();
    await admin.sees('Service coordination rate was sent for approval.');
    assert.equal(count('policy_proposal'), '1');
    assert.equal(count('policy_rule'), rules);
    assert.equal(await admin.button('Approve value').count(), 0);
    await admin.accessible('own proposal');

    await supervisor.page.getByRole('link', { name: 'Policy values' }).click();
    await supervisor.sees('$21.50 for each unit.');
    await supervisor.accessible('proposal to decide');
    await supervisor.screenshot('supervisor-policy-values');
    await supervisor.page.getByLabel('What you checked, or why you decline').fill('Compared with the synthetic letter');
    await supervisor.button('Approve value').click();
    await supervisor.sees('Service coordination rate was approved.');
    await supervisor.sees('Starts later');
    assert.equal(Number(count('policy_rule')), Number(rules) + 1);
    await coordinator.go('/policy-values');
    await coordinator.alert('Administrator or supervisor access required.');
  });

  await run.check('who can bill: enroll a coordinator, lose the answer, save once, end it, and see it on a line', async () => {
    const { page } = admin;
    const count = () => Number(sql('SELECT count(*) FROM billing_authority'));
    await page.getByRole('link', { name: 'Who can bill' }).click();
    await admin.sees('Agency A Billing (fictional), provider number SYN-0001');
    await admin.accessible('who can bill');
    await admin.button('Add a record').click();
    await page.getByLabel('What to record').selectOption('rendering');
    await page.getByLabel('Coordinator', { exact: true }).selectOption({ index: 1 });
    await page.getByLabel('From').fill('2027-01-01');
    await page.getByLabel('Reference, such as the agreement or enrollment number').fill('Synthetic enrollment letter');
    await page.getByLabel('Basis').selectOption('invented');
    await admin.accessible('enrollment form');
    const before = count();
    await page.route('**/api/workspace/billing-authority', async route => {
      await route.fetch();
      await route.abort('connectionreset');
    }, { times: 1 });
    await admin.expecting(/ERR_CONNECTION_RESET/, () => admin.button('Record').click());
    await admin.alert('The outcome is uncertain.');
    await admin.button('Record').click();
    await admin.sees('Recorded.');
    assert.equal(count(), before + 1);
    await admin.button('Record the end of Synthetic enrollment letter').click();
    await page.getByLabel('Last day it covers').fill('2027-06-30');
    await page.getByLabel('Reference, such as the termination letter').fill('Synthetic end letter');
    await page.getByLabel('Basis').selectOption('invented');
    await admin.button('Record the end').click();
    await admin.sees('The end was recorded.');
    await admin.sees('Ended early');
    await admin.accessible('ended enrollment');
    await admin.screenshot('admin-who-can-bill');
    // A therapy provider, whose visits coordinators record from the signed session notes.
    await admin.button('Add a record').click();
    await page.getByLabel('What to record').selectOption('provider');
    await page.getByLabel('Service they give').selectOption('speech');
    await page.getByLabel('Name of the provider').fill('Synthetic Speech Therapist');
    await page.getByLabel('Provider number').fill('SLP-0001');
    await page.getByLabel('From').fill('2026-01-01');
    await page.getByLabel('Reference, such as the agreement or enrollment number').fill('Synthetic provider roster');
    await page.getByLabel('Basis').selectOption('invented');
    await admin.accessible('provider form');
    await admin.button('Record').click();
    await admin.sees('Synthetic Speech Therapist, Speech, provider number SLP-0001');
    await coordinator.go('/billing-authority');
    await coordinator.alert('Administrator or supervisor access required.');
    await biller.go('/billing/lines/DEMO-LINE-001');
    await biller.sees('Who may bill this day');
    await biller.sees('Medicaid, through the fiscal agent');
    await biller.sees('enrolled on this day');
  });

  await run.check('documents: ask, file, lose the answer, save once, and verify as someone else', async () => {
    const { page } = coordinator;
    const count = table => sql(`SELECT count(*) FROM ${table}`);
    const letter = { name: 'letter.pdf', mimeType: 'application/pdf', buffer: Buffer.from('%PDF-1.7\nSynthetic letter') };
    await coordinator.go('/cases/DEMO-001/coordinator');
    await page.getByRole('link', { name: 'Documents', exact: true }).click();
    await coordinator.sees('No documents were asked for.');
    await coordinator.accessible('empty documents');

    await coordinator.button('Ask for a document').click();
    await page.getByLabel('Kind of document').selectOption('progress_report');
    await page.getByLabel('What you need').fill('Synthetic progress report');
    await page.getByLabel('Who must provide it').fill('Synthetic therapist');
    await coordinator.accessible('document request form');
    await coordinator.button('Save request').click();
    const request = page.locator('[data-request]');
    await request.getByText('Not sent yet').waitFor();
    await request.getByRole('button', { name: /^Record as sent/ }).click();
    await request.getByLabel('Sent on').fill(await page.evaluate(() => document.querySelector('[data-request] input[type=date]').max));
    await coordinator.accessible('request step form');
    await request.getByRole('button', { name: 'Record as sent' }).click();
    await request.getByText('Sent, not returned').waitFor();

    // EI-15: a letter is filed as the report. The answer to the save is lost.
    await request.getByRole('button', { name: /^File the answer/ }).click();
    await page.getByLabel('File', { exact: true }).setInputFiles({ ...letter, buffer: Buffer.alloc(16 * 1024 * 1024 + 1) });
    await coordinator.alert('This file is larger than 16 MB.');
    await page.getByLabel('File', { exact: true }).setInputFiles(letter);
    await page.getByLabel('Short description').fill('Synthetic letter');
    await page.getByLabel('Received on').fill(await page.getByLabel('Received on').getAttribute('max'));
    await coordinator.accessible('document form');
    await page.route('**/api/workspace/cases/DEMO-001/documents', async route => {
      await route.fetch();
      await route.abort('connectionreset');
    }, { times: 1 });
    await coordinator.expecting(/ERR_CONNECTION_RESET/, () => coordinator.button('File document').click());
    await coordinator.alert('The outcome is uncertain.');
    await coordinator.button('File document').click();
    await coordinator.sees('The document was filed.');
    assert.equal(count('case_document_upload'), '1');
    await request.getByText('Returned, not verified').waitFor();
    assert.equal(await coordinator.button('Record decision').count(), 0);
    await coordinator.accessible('filed document');

    // The supervisor must open the original before the decision is possible.
    const review = supervisor.page;
    await supervisor.go('/queue');
    await review.getByRole('link', { name: 'Documents of DEMO-001' }).click();
    await supervisor.sees('Waiting for a supervisor');
    assert.equal(await supervisor.button('Record decision').isDisabled(), true);
    await supervisor.accessible('document to open');
    const [file] = await Promise.all([review.waitForEvent('download'),
      review.getByRole('button', { name: 'Open original of Synthetic letter' }).click()]);
    assert.deepEqual(readFileSync(await file.path()), letter.buffer);
    await review.getByLabel('What this document really is').selectOption('progress_report');
    assert.equal(await review.getByLabel('Request that it completes').inputValue(), sql('SELECT id FROM document_request'));
    await review.getByLabel('What this document really is').selectOption('other');
    await review.getByLabel('What you checked').fill('This is a letter without progress data');
    await supervisor.accessible('document decision');
    await supervisor.screenshot('supervisor-documents');
    await supervisor.button('Record decision').click();
    await supervisor.sees('Synthetic letter: your decision was recorded.');
    await supervisor.sees('Returned, not verified');
    assert.equal(count('document_review'), '1');
    await admin.go('/cases/DEMO-001/documents');
    await admin.alert('Coordinator or supervisor access required.');
  });

  await run.check('evidence: verify a first visit from its record, lose the answer, save once, and close the task', async () => {
    const { page } = coordinator, review = supervisor.page;
    const count = table => sql(`SELECT count(*) FROM ${table}`);
    await coordinator.go('/cases/DEMO-001/documents');
    await coordinator.button('File a document').click();
    await page.getByLabel('File', { exact: true }).setInputFiles({ name: 'visit.pdf', mimeType: 'application/pdf',
      buffer: Buffer.from('%PDF-1.7\nSynthetic visit record') });
    await page.getByLabel('What you think it is').selectOption('attendance_page');
    await page.getByLabel('Short description').fill('Synthetic visit record');
    await page.getByLabel('Received on').fill(await page.getByLabel('Received on').getAttribute('max'));
    await coordinator.button('File document').click();
    await coordinator.sees('The document was filed.');

    await supervisor.go('/queue');
    await review.getByRole('link', { name: 'Review evidence of DEMO-001' }).click();
    const visit = review.locator('[data-evidence="stage|verified_first_visit|SVC-DEMO-OT"]');
    await visit.getByText('Not verified').waitFor();
    await supervisor.accessible('evidence list');
    await visit.getByRole('button', { name: /^Review: First visit/ }).click();
    await visit.getByLabel('Document', { exact: true }).selectOption({ label: 'Synthetic visit record, not verified yet' });
    assert.equal(await visit.getByLabel('Does it prove this?').isDisabled(), true);
    await supervisor.accessible('evidence before opening');

    // First what the document is, then what it proves.
    await visit.getByRole('link', { name: 'Go to Documents' }).click();
    const document = review.locator('[data-document]').filter({ hasText: 'Synthetic visit record' });
    await Promise.all([review.waitForEvent('download'), document.getByRole('button', { name: /^Open original/ }).click()]);
    await document.getByLabel('What this document really is').selectOption('attendance_page');
    await document.getByLabel('What you checked').fill('Signed record of one synthetic visit');
    await document.getByRole('button', { name: 'Record decision' }).click();
    await supervisor.sees('Synthetic visit record: your decision was recorded.');
    await review.getByRole('link', { name: 'Evidence', exact: true }).click();
    await visit.getByRole('button', { name: /^Review: First visit/ }).click();
    await visit.getByLabel('Document', { exact: true }).selectOption({ label: 'Synthetic visit record, attendance page' });
    await visit.getByLabel('Does it prove this?').selectOption('verified');
    const day = localInput(-24 * 60).slice(0, 10);
    await visit.getByLabel('Visit started').fill(`${day}T10:30`);
    await visit.getByLabel('Visit ended').fill(`${day}T10:00`);
    await visit.getByLabel('What you checked').fill('Times and signature on the synthetic record');
    await supervisor.expecting(refused(409, '/reviews'), () => visit.getByRole('button', { name: 'Record decision' }).click());
    await supervisor.alert('The time is not possible.');
    await visit.getByLabel('Visit ended').fill(`${day}T11:00`);
    await supervisor.accessible('evidence decision');
    await supervisor.screenshot('supervisor-evidence');
    await review.route('**/evidence/stage/verified_first_visit/reviews', async route => {
      await route.fetch();
      await route.abort('connectionreset');
    }, { times: 1 });
    await supervisor.expecting(/ERR_CONNECTION_RESET/, () => visit.getByRole('button', { name: 'Record decision' }).click());
    await supervisor.alert('The outcome is uncertain.');
    await visit.getByRole('button', { name: 'Record decision' }).click();
    await supervisor.sees('your decision was recorded.');
    await visit.getByText('Verified', { exact: true }).waitFor();
    assert.equal(count('browser_evidence_review'), '1');
    assert.equal(count('stage_evidence_review'), '1');

    const note = review.locator('[data-evidence^="signing|"]').first();
    await note.getByRole('button', { name: /^Review: Signature/ }).click();
    await note.getByText('Fingerprint of this note').waitFor();
    await supervisor.accessible('signature review');

    // Dates of a service start need their own assignment, because they may reveal consent.
    const signature = review.locator('[data-evidence^="staffing|"][data-evidence$="|parent_signature"]');
    await supervisor.sees('Dates of service starts are not shown');
    assert.equal(await signature.count(), 0);
    await admin.go('/admin/assignments');
    await admin.page.getByLabel('Case ID').fill('DEMO-001');
    await admin.button('Open case').click();
    const consentAccess = admin.page.locator('[data-access-scope="consents"]');
    await consentAccess.getByLabel('Supervisor').selectOption('DEMO-REVIEWER');
    await admin.button('Grant access', consentAccess).click();
    await admin.sees('Access granted to DEMO-REVIEWER.');
    await supervisor.go('/cases/DEMO-001/evidence');
    await signature.getByRole('button', { name: /^Review: Parent signature date/ }).click();
    await signature.getByText('2026-10-12').waitFor();
    await signature.getByLabel('Document', { exact: true }).selectOption({ label: 'Synthetic visit record, attendance page' });
    await signature.getByLabel('Does it prove this?').selectOption('rejected');
    await signature.getByLabel('What you checked').fill('The synthetic record shows no signature');
    await supervisor.accessible('staffing evidence');
    await signature.getByRole('button', { name: 'Record decision' }).click();
    await supervisor.sees('Parent signature date: occupational therapy: your decision was recorded.');
  });

  await run.check('decision-makers: name a person from a document, verify the authority once, then withdraw it', async () => {
    const review = supervisor.page, count = table => sql(`SELECT count(*) FROM ${table}`);
    const panel = review.locator('section').filter({ has: review.getByRole('heading', { name: 'Decision-makers' }) });
    await panel.getByText('Name a person from a document', { exact: true }).click();
    await panel.getByLabel('Document that names the person').selectOption({ label: 'Synthetic visit record' });
    await panel.getByLabel('Full name, as the document shows it').fill('Nobody Example');
    await supervisor.expecting(refused(409, '/people'), () => panel.getByRole('button', { name: 'Name this person' }).click());
    await supervisor.alert('EISC knows no verified person');
    await panel.getByLabel('Full name, as the document shows it').fill('Avery Example');
    await panel.getByRole('button', { name: 'Name this person' }).click();
    await supervisor.sees('Avery Example is linked to this case.');
    await panel.getByText('Nobody has verified this person').waitFor();
    assert.equal(count('document_person'), '1');

    await panel.getByText("Review a person's authority", { exact: true }).click();
    await panel.getByLabel('Person', { exact: true }).selectOption('PRN-001');
    await panel.getByLabel('Service', { exact: true }).selectOption('SVC-DEMO-OT');
    await panel.getByLabel('Purpose', { exact: true }).selectOption('cpse_transition');
    await supervisor.accessible('decision-makers');
    await panel.getByRole('button', { name: 'Start review' }).click();
    await panel.getByLabel('Document', { exact: true }).selectOption({ label: 'Synthetic visit record, names Avery Example' });
    await panel.getByLabel(/^Relationship to the child/).selectOption('parent');
    await panel.getByLabel('May this person decide?').selectOption('authorized');
    await panel.getByLabel('From this day').fill('2026-10-01');
    await panel.getByLabel('What you checked').fill('The synthetic record names the parent');
    await supervisor.accessible('authority decision');
    await supervisor.screenshot('supervisor-decision-maker');
    await review.route('**/decision-makers/PRN-001/reviews', async route => {
      await route.fetch();
      await route.abort('connectionreset');
    }, { times: 1 });
    await supervisor.expecting(/ERR_CONNECTION_RESET/, () => panel.getByRole('button', { name: 'Record decision' }).click());
    await supervisor.alert('The outcome is uncertain.');
    await panel.getByRole('button', { name: 'Record decision' }).click();
    await supervisor.sees('Avery Example: your decision was recorded.');
    const decision = panel.locator('[data-authority="PRN-001|SVC-DEMO-OT|cpse_transition"]');
    await decision.getByText('May decide').first().waitFor();
    assert.equal(count('decision_authority_review'), '1');

    await decision.getByRole('button', { name: /^Review again/ }).click();
    await decision.getByLabel('Document', { exact: true }).selectOption({ label: 'Synthetic visit record, names Avery Example' });
    await decision.getByLabel(/^Relationship to the child/).selectOption('parent');
    await decision.getByLabel('May this person decide?').selectOption('revoked');
    await decision.getByLabel('From this day').fill('2026-10-01');
    await decision.getByLabel('What you checked').fill('The synthetic authority was withdrawn');
    await decision.getByRole('button', { name: 'Record decision' }).click();
    await decision.getByText('Withdrawn').first().waitFor();
    await supervisor.accessible('withdrawn authority');
    assert.equal(count('decision_authority_review'), '2');
  });

  await run.check('evidence: the coordinator closes the task with the verified visit', async () => {
    const { page } = coordinator;

    // Verifying closed nothing. The coordinator does that.
    assert.equal(sql("SELECT status FROM task WHERE kind='confirm_first_visit' AND service_id='SVC-DEMO-OT'"), 'open');
    await coordinator.go('/cases/DEMO-001/coordinator');
    const task = sql("SELECT id FROM task WHERE kind='confirm_first_visit' AND service_id='SVC-DEMO-OT'");
    await page.getByTestId(`task-${task}`).getByRole('button', { name: 'Review task' }).click();
    await page.locator('#closing-evidence').selectOption(sql("SELECT id FROM event WHERE kind='first_visit' ORDER BY st_known_at DESC LIMIT 1"));
    await coordinator.button('Close task with selected evidence').click();
    await coordinator.acknowledge();
    assert.equal(sql("SELECT status FROM task WHERE kind='confirm_first_visit' AND service_id='SVC-DEMO-OT'"), 'closed');
    await coordinator.go('/cases/DEMO-001/evidence');
    await coordinator.alert('Supervisor access required.');
  });

  await run.check('referral: enter, lose the answer, save once, verify, admit, and hold a conflicting one', async () => {
    const { page } = coordinator, review = supervisor.page;
    const count = table => sql(`SELECT count(*) FROM ${table}`);
    const cases = Number(count('"case"'));
    const referral = { name: 'referral.pdf', mimeType: 'application/pdf', buffer: Buffer.from('%PDF-1.7\nSynthetic referral') };
    const enter = async (name, born, number) => {
      await coordinator.button('Enter a referral').click();
      await page.getByLabel('Referral document').setInputFiles({ ...referral, buffer: Buffer.concat([referral.buffer, Buffer.from(born)]) });
      await page.getByLabel("Child's name").fill(name);
      await page.getByLabel('Referral date').fill('2026-09-01');
      await page.getByLabel('Birth date').fill(born);
      await page.getByLabel('EI number').fill(number);
    };
    await coordinator.go('/queue');
    await page.getByRole('link', { name: 'Referrals', exact: true }).click();
    await coordinator.sees('No referrals are waiting.');
    await enter('Rowan Synthetic', '2024-05-15', 'syn-ei-100');
    await coordinator.accessible('referral form');
    await page.route('**/api/workspace/referrals', async route => {
      await route.fetch();
      await route.abort('connectionreset');
    }, { times: 1 });
    await coordinator.expecting(/ERR_CONNECTION_RESET/, () => coordinator.button('Save referral').click());
    await coordinator.alert('The outcome is uncertain.');
    await coordinator.button('Save referral').click();
    await coordinator.sees('The referral was saved.');
    assert.equal(count('referral_entry'), '1');
    assert.equal(await coordinator.button('Record decision').count(), 0);

    const decide = async (name, decision, finding) => {
      const item = review.locator('[data-referral]', { hasText: name });
      assert.equal(await item.getByRole('button', { name: 'Record decision' }).isDisabled(), true);
      const [file] = await Promise.all([review.waitForEvent('download'), item.getByRole('button', { name: /^Open original/ }).click()]);
      assert.match(file.suggestedFilename(), /^EISC-referral-[0-9a-f]{12}\.pdf$/);
      await item.getByLabel('Your decision').selectOption(decision);
      if (decision === 'verified') await item.getByLabel('First coordinator').selectOption(coordinator.id);
      await item.getByLabel('What you compared').fill(finding);
      return item;
    };
    await supervisor.go('/referrals');
    const first = await decide('Rowan Synthetic', 'verified', 'Compared with the synthetic referral');
    await supervisor.accessible('referral decision');
    await first.getByRole('button', { name: 'Record decision' }).click();
    await supervisor.sees('Rowan Synthetic: your decision was recorded.');
    await supervisor.sees('Verified, not admitted yet');

    // Without the approved deadlines nothing is created.
    await coordinator.go('/referrals');
    const admit = page.getByRole('button', { name: 'Admit Rowan Synthetic' });
    await coordinator.expecting(refused(409, '/admission'), () => admit.click());
    await coordinator.alert('An approved policy value is missing');
    assert.equal(Number(count('"case"')), cases);
    sql(`INSERT INTO policy_rule(agency_id,id,jurisdiction,activity,source_doc_id,section,effective_from,rule_json,version,created_by,created_at)
      SELECT a.id,'SYN-'||activity,'SYNTHETIC',activity,'SYNTHETIC-NOT-AUTHORITATIVE','fixture','2026-01-01',
        jsonb_build_object('calendar_days',days,'anchor_is_day_one',true),1,'TEST',clock_timestamp()
      FROM agency a CROSS JOIN (VALUES ('initial_contact',7),('initial_appointment',30),('mde_packet',30)) p(activity,days)
      WHERE a.id=(SELECT agency_id FROM referral_entry)`);
    await admit.click();
    await coordinator.sees('Rowan Synthetic was admitted.');
    await coordinator.accessible('admitted referral');
    assert.equal(Number(count('"case"')), cases + 1);
    assert.equal(sql(`SELECT (t.due_at AT TIME ZONE 'America/New_York')::date FROM task t JOIN "case" c ON c.agency_id=t.agency_id
      AND c.id=t.case_id WHERE c.ei_number='SYN-EI-100' AND t.kind='referral_day_45'`), '2026-10-15');
    await page.getByRole('link', { name: 'Open case of Rowan Synthetic' }).click();
    await page.getByRole('heading', { name: 'Outstanding commitments' }).waitFor();
    await coordinator.accessible('admitted case');

    // The same EI number with another birth date never becomes a case.
    await coordinator.go('/referrals');
    await enter('Robin Synthetic', '2024-06-16', 'SYN-EI-100');
    await coordinator.button('Save referral').click();
    await coordinator.sees('Conflict: the EI number is already in use');
    await supervisor.go('/referrals');
    const second = await decide('Robin Synthetic', 'verified', 'Compared with the synthetic referral');
    await supervisor.expecting(refused(409, '/reviews'), () => second.getByRole('button', { name: 'Record decision' }).click());
    await supervisor.alert('The identity conflicts with another record');
    await supervisor.accessible('conflicting referral');
    await supervisor.screenshot('supervisor-referrals');
    await second.getByLabel('Your decision').selectOption('hold');
    await second.getByRole('button', { name: 'Record decision' }).click();
    await second.getByText('On hold').waitFor();
    assert.equal(Number(count('"case"')), cases + 1);
    await admin.go('/referrals');
    await admin.alert('Coordinator or supervisor access required.');
  });

  await run.check('name: propose, lose the answer, save once, approve, and keep the change form open', async () => {
    const { page } = coordinator, review = supervisor.page;
    const count = table => sql(`SELECT count(*) FROM ${table}`);
    const people = count('person'), forms = "document_request WHERE kind='change_form'";
    const former = sql(`SELECT p.display_name FROM person p JOIN "case" c ON c.child_id=p.id WHERE c.id='DEMO-001'`);
    const corrected = 'Maya Corrected';
    await coordinator.go('/cases/DEMO-001/coordinator');
    await page.getByRole('link', { name: 'Child and family', exact: true }).click();
    await coordinator.sees('The name was never corrected.');
    await coordinator.button('Correct the name').click();
    assert.equal(await coordinator.button('Send for approval').isDisabled(), true);
    await page.getByLabel('Full name, as the document shows it').fill(corrected);
    await page.getByLabel('Verified document that shows it').selectOption({ index: 1 });
    await page.getByLabel('Why the name changes').fill('The certificate shows another family name');
    await coordinator.accessible('name correction form');
    await page.route('**/api/workspace/cases/DEMO-001/family/names', async route => {
      await route.fetch();
      await route.abort('connectionreset');
    }, { times: 1 });
    await coordinator.expecting(/ERR_CONNECTION_RESET/, () => coordinator.button('Send for approval').click());
    await coordinator.alert('The outcome is uncertain.');
    await coordinator.button('Send for approval').click();
    await coordinator.sees('The correction was sent.');
    assert.equal(count('child_name_correction'), '1');
    await page.getByRole('heading', { level: 1, name: former }).waitFor();
    assert.equal(await coordinator.button('Record decision').count(), 0);

    await supervisor.go('/queue');
    await review.getByRole('link', { name: '1 waiting, child and family of DEMO-001' }).click();
    const item = review.locator('[data-correction]');
    await Promise.all([review.waitForEvent('download'), item.getByRole('button', { name: /^Open original/ }).click()]);
    await item.getByLabel('Your decision').selectOption('approved');
    await item.getByLabel('What you checked').fill('The certificate shows this name');
    await supervisor.accessible('name decision');
    await supervisor.screenshot('supervisor-name-correction');
    await item.getByRole('button', { name: 'Record decision' }).click();
    await supervisor.sees(`The name is now ${corrected}.`);
    await item.getByText('Not sent yet').waitFor();
    assert.equal(count('person'), people);
    assert.equal(count(forms), '1');

    for (const path of ['/queue', '/cases/DEMO-001/coordinator', '/cases/DEMO-001/documents', '/cases/DEMO-001/closing']) {
      await coordinator.go(path);
      await page.getByText(corrected).first().waitFor();
      // Earlier contact notes keep it. They are folded.
      assert.equal(await page.getByText(former).locator('visible=true').count(), 0, `${path} still shows the old name.`);
    }
    await coordinator.go('/cases/DEMO-001/documents');
    const form = page.locator('[data-request]', { hasText: 'Change form for the corrected name' });
    await form.getByText('Not sent yet').waitFor();
    await form.getByRole('button', { name: /^Record as sent/ }).click();
    await form.getByLabel('Sent on').fill(await form.getByLabel('Sent on').getAttribute('max'));
    await form.getByRole('button', { name: 'Record as sent' }).click();
    await form.getByText('Sent, not returned').waitFor();
    await page.getByRole('link', { name: 'Child and family', exact: true }).click();
    await page.getByText('Sent, not returned').waitFor();
    await coordinator.accessible('corrected name');
    await admin.go('/cases/DEMO-001/family');
    await admin.alert('Coordinator or supervisor access required.');
  });

  await run.check('family: an address saved once, a move that flags the signed plan, and a caregiver', async () => {
    const { page } = coordinator, review = supervisor.page;
    const panel = title => page.locator('section.panel', { has: page.getByRole('heading', { level: 2, name: title, exact: true }) });
    const plan = () => sql(`SELECT md5((SELECT jsonb_agg(to_jsonb(p) ORDER BY id,version) FROM plan p)::text
      ||(SELECT jsonb_agg(to_jsonb(s) ORDER BY id) FROM service s)::text)`);
    const signed = plan(), authority = sql('SELECT count(*) FROM decision_authority_review');
    const address = async (street, from) => {
      await page.getByLabel('Street and number').fill(street);
      await page.getByLabel('City', { exact: true }).fill('Brooklyn');
      await page.getByLabel('ZIP code').fill('11201');
      await page.getByLabel('True since').fill(from);
      await page.getByLabel('Who told you, and how').fill('Parent, by phone');
    };
    await coordinator.go('/cases/DEMO-001/family');
    await coordinator.button('Add address').click();
    await address('1 Synthetic Street', '2026-01-01');
    await coordinator.accessible('address form');
    await page.route('**/api/workspace/cases/DEMO-001/family/records', async route => {
      await route.fetch();
      await route.abort('connectionreset');
    }, { times: 1 });
    await coordinator.expecting(/ERR_CONNECTION_RESET/, () => coordinator.button('Save').click());
    await coordinator.alert('The outcome is uncertain.');
    await coordinator.button('Save').click();
    await coordinator.sees('Saved. Earlier entries stay in the history.');
    // The seeded insurance entries of the demo cases are not counted.
    assert.equal(sql("SELECT count(*) FROM family_record WHERE id NOT LIKE '5eed%'"), '1');
    assert.equal(await page.locator('[data-plan-address]').count(), 0);

    await page.getByRole('button', { name: 'Record a change of the address' }).click();
    assert.equal(await page.getByLabel('Street and number').inputValue(), '');
    await address('2 Synthetic Street', '2026-12-01');
    await coordinator.button('Save').click();
    await page.locator('[data-plan-address=different]').waitFor();
    await panel('Address').getByText('2 Synthetic Street, Brooklyn, NY 11201').first().waitFor();

    await coordinator.button('Add caregiver').click();
    await page.getByLabel('Full name').fill('Blake Synthetic');
    await page.getByLabel('Phone (optional)').fill('212-555-0100');
    await page.getByLabel('Relationship to the child').selectOption('relative');
    await page.getByLabel('Interpreter', { exact: true }).selectOption('needed');
    await page.getByLabel('True since').fill('2026-12-01');
    await page.getByLabel('Who told you, and how').fill('Parent, by phone');
    await coordinator.accessible('caregiver form');
    await coordinator.button('Save').click();
    await panel('Caregivers').getByText('Blake Synthetic, Relative, 212-555-0100').first().waitFor();
    await page.getByRole('button', { name: 'End the role of Blake Synthetic' }).click();
    await page.getByLabel('Ended on').fill('2026-12-02');
    await page.getByLabel('Who told you, and how').fill('Parent, by phone');
    await coordinator.button('Save').click();
    await coordinator.sees('No caregiver recorded.');
    await panel('Caregivers').locator('summary').click();
    await panel('Caregivers').getByText('Blake Synthetic is no longer a caregiver').waitFor();

    await coordinator.button('Add language').click();
    await page.getByLabel('Language spoken at home').fill('Spanish');
    await page.getByLabel('True since').fill('2026-01-01');
    await page.getByLabel('Who told you, and how').fill('Parent, by phone');
    await coordinator.button('Save').click();
    await panel('Language').getByText('Spanish').first().waitFor();
    await coordinator.accessible('family record');
    await coordinator.screenshot('coordinator-family');

    // The case page says it too. The signed plan and the authority to sign are as before.
    await coordinator.go('/cases/DEMO-001/coordinator');
    await page.getByText('The family moved after the plan was signed.').waitFor();
    await coordinator.accessible('case with a new address');
    assert.equal(plan(), signed);
    assert.equal(sql('SELECT count(*) FROM decision_authority_review'), authority);
    await supervisor.go('/cases/DEMO-001/family');
    await review.getByText('2 Synthetic Street, Brooklyn, NY 11201').first().waitFor();
    assert.equal(await review.getByRole('button', { name: /^(Record a change|Add )/ }).count(), 0);
  });

  await run.check('assignment: no deadline, then late, a problem reported once, and checked with every fact', async () => {
    const { page } = coordinator, review = supervisor.page;
    const caseId = sql(`SELECT id FROM "case" WHERE ei_number='SYN-EI-100'`);
    const row = review.locator(`[data-assignment-case="${caseId}"]`);
    await supervisor.go('/queue');
    await supervisor.sees('Nobody has approved a deadline for this check.');
    assert.equal(await row.count(), 0);
    sql(`INSERT INTO policy_rule(agency_id,id,jurisdiction,activity,source_doc_id,section,effective_from,rule_json,version,created_by,created_at)
      SELECT agency_id,'SYN-assignment-check','SYNTHETIC','assignment_check','SYNTHETIC-NOT-AUTHORITATIVE','fixture','2026-01-01',
        '{"calendar_days":2,"anchor_is_day_one":false}',1,'TEST',clock_timestamp() FROM "case" WHERE id='${caseId}'`);
    await supervisor.button('Refresh supervision queue').click();
    await row.getByText('Late', { exact: true }).waitFor();
    await row.getByText('2026-09-03').waitFor();
    // This supervisor verified the referral and has no access to the case.
    assert.equal(await row.getByRole('link').count(), 0);
    await supervisor.accessible('late assignment check');

    await coordinator.go(`/cases/${caseId}/coordinator`);
    await page.getByRole('link', { name: 'Check this assignment' }).click();
    await page.getByText('Still missing: address, caregiver, language.').waitFor();
    await page.getByLabel('Result').selectOption('problem');
    await page.getByLabel('What is wrong').fill('The family has no permanent address yet');
    await coordinator.accessible('assignment check');
    await page.route(`**/api/workspace/cases/${caseId}/family/assignment-checks`, async route => {
      await route.fetch();
      await route.abort('connectionreset');
    }, { times: 1 });
    await coordinator.expecting(/ERR_CONNECTION_RESET/, () => coordinator.button('Record check').click());
    await coordinator.alert('The outcome is uncertain.');
    await coordinator.button('Record check').click();
    await coordinator.sees('The problem was recorded.');
    assert.equal(sql('SELECT count(*) FROM case_assignment_check'), '1');
    await supervisor.button('Refresh supervision queue').click();
    await row.getByText('The family has no permanent address yet').waitFor();
    await supervisor.screenshot('supervisor-assignment-checks');

    const save = async (button, fields, choices = {}) => {
      await coordinator.button(button).click();
      for (const [label, value] of Object.entries(choices)) await page.getByLabel(label, { exact: true }).selectOption(value);
      for (const [label, value] of Object.entries(fields)) await page.getByLabel(label, { exact: true }).fill(value);
      await coordinator.accessible(button);
      await coordinator.button('Save').click();
      await coordinator.sees('Saved. Earlier entries stay in the history.');
    };
    const known = { 'True since': '2026-08-01', 'Who told you, and how': 'Parent, by phone' };
    await save('Add address', { 'Street and number': '3 Synthetic Street', City: 'Brooklyn', 'ZIP code': '11201', ...known });
    await save('Add caregiver', { 'Full name': 'Avery Synthetic', ...known }, { 'Relationship to the child': 'parent', Interpreter: 'not_needed' });
    await save('Add language', { 'Language spoken at home': 'Spanish', ...known });
    await save('Add insurance', { 'Name of the insurance': 'Synthetic Health', 'Member number (optional)': 'SYN-1', 'Covered since': '2026-08-01',
      'Who told you, and how': 'Parent, by phone' }, { Coverage: 'commercial' });
    await page.getByText('Commercial insurance, Synthetic Health, number SYN-1').first().waitFor();
    await save('Add notice', { 'Given to': 'Avery Synthetic', 'Given on': '2026-09-02', 'Where this is documented': 'Signed copy in the paper file' },
      { Notice: 'family_rights', 'How it was given': 'in_person' });
    await page.getByText('Family rights, to Avery Synthetic, In person').first().waitFor();

    await page.getByLabel('Result').selectOption('confirmed');
    await coordinator.button('Record check').click();
    await coordinator.sees('The assignment is checked.');
    await coordinator.screenshot('coordinator-assignment-check');
    await coordinator.go(`/cases/${caseId}/coordinator`);
    await page.getByRole('heading', { name: 'Outstanding commitments' }).waitFor();
    assert.equal(await page.locator('[data-assignment-check]').count(), 0);
    await supervisor.button('Refresh supervision queue').click();
    await review.getByRole('heading', { name: 'Assignment checks' }).waitFor();
    await row.waitFor({ state: 'detached' });
  });

  // The coordinator files a document of the case, and the supervisor opens and verifies it.
  const fileVerified = async (root, kind, label) => {
    const { page } = coordinator, review = supervisor.page;
    await coordinator.go(`${root}/documents`);
    await coordinator.button('File a document').click();
    await page.getByLabel('What you think it is').selectOption(kind);
    await page.getByLabel('File', { exact: true }).setInputFiles({ name: 'form.pdf', mimeType: 'application/pdf', buffer: Buffer.from(`%PDF-1.7\n${label}`) });
    await page.getByLabel('Short description').fill(label);
    await page.getByLabel('Received on').fill(await page.getByLabel('Received on').getAttribute('max'));
    await coordinator.button('File document').click();
    await coordinator.sees('The document was filed.');
    await supervisor.go(`${root}/documents`);
    const document = review.locator('[data-document]').filter({ has: review.getByRole('heading', { name: label, exact: true }) });
    await Promise.all([review.waitForEvent('download'), document.getByRole('button', { name: `Open original of ${label}` }).click()]);
    await document.getByLabel('What this document really is').selectOption(kind);
    await document.getByLabel('What you checked').fill('This is what its description says');
    await supervisor.button('Record decision', document).click();
    await supervisor.sees(`${label}: your decision was recorded.`);
  };

  await run.check('plan: entered from the signed form, saved once, approved by another person, and only speech is staffed', async () => {
    const { page } = coordinator, review = supervisor.page;
    const caseId = sql(`SELECT id FROM "case" WHERE ei_number='SYN-EI-100'`), root = `/cases/${caseId}`;
    const services = () => sql(`SELECT coalesce(string_agg(discipline||' '||frequency||' '||duration_minutes||' '||mode||' '||coalesce(authorization_id,'-'),'; ' ORDER BY discipline),'')
      FROM service WHERE case_id='${caseId}'`);
    await coordinator.go(`${root}/plan`);
    await coordinator.sees('You need access to the plan of this case.');
    await coordinator.accessible('plan without access');

    await admin.go('/admin/assignments');
    await admin.page.getByLabel('Exact case ID').fill(caseId);
    await admin.button('Open case').click();
    for (const scope of ['plans', 'staffing'])
      await admin.page.locator(`[data-access-scope=${scope}]`).getByRole('button', { name: 'Grant to OSC-001' }).click();
    const evidence = admin.page.locator('[data-access-scope=documents_review]');
    await evidence.getByLabel('Supervisor').selectOption('DEMO-REVIEWER');
    await admin.button('Grant access', evidence).click();
    await admin.sees('Access granted to DEMO-REVIEWER.');

    // Before the plan, an offer of two weekly visits approves nothing and starts nothing (guide case EI-06).
    await coordinator.go(`${root}/plan`);
    await coordinator.button('Record an offer').click();
    await page.getByLabel('Who offers').fill('Synthetic Speech Agency');
    await page.getByLabel('Service', { exact: true }).selectOption('speech');
    await page.getByLabel('Visits a week offered').fill('2');
    await page.getByLabel('Offered on').fill('2026-10-05');
    await page.getByLabel('Who told you, and how').fill('Agency, by phone');
    await page.getByLabel('Days, times and limits (optional)').fill('Tuesday and Thursday mornings');
    await coordinator.accessible('offer form');
    await page.route(`**/api/workspace/cases/${caseId}/plan/offers`, async route => {
      await route.fetch();
      await route.abort('connectionreset');
    }, { times: 1 });
    await coordinator.expecting(/ERR_CONNECTION_RESET/, () => coordinator.button('Save offer').click());
    await coordinator.alert('The outcome is uncertain.');
    await coordinator.button('Save offer').click();
    await coordinator.sees('The offer was saved. It approves no visits.');
    assert.equal(sql('SELECT count(*) FROM early_offer'), '1');
    assert.equal(services(), '');
    await page.getByText('Approved visits: none. Services started: none.').waitFor();
    await page.getByText('Reported, not verified').waitFor();
    await coordinator.accessible('offers before the plan');
    await coordinator.screenshot('coordinator-offer');

    await fileVerified(root, 'family_plan', 'Synthetic signed plan');

    await coordinator.go(`${root}/coordinator`);
    await page.getByRole('link', { name: 'Family plan', exact: true }).click();
    await coordinator.button('Enter the signed plan').click();
    await page.getByLabel('Signed plan', { exact: true }).selectOption({ label: 'Synthetic signed plan' });
    await page.getByLabel('Signed on').fill('2026-10-12');
    await page.getByLabel('Effective from').fill('2026-10-12');
    await page.getByLabel('Outcome 1', { exact: true }).fill('Rowan asks for a snack with a word');
    const service = number => page.getByRole('group', { name: `Service ${number}`, exact: true });
    const fill = async (number, choices, fields) => {
      for (const [label, value] of Object.entries(choices)) await service(number).getByLabel(label, { exact: true }).selectOption(value);
      for (const [label, value] of Object.entries(fields)) await service(number).getByLabel(label, { exact: true }).fill(value);
    };
    await fill(1, { Service: 'speech', 'The family\'s answer': 'accepted', Where: 'home' }, { 'Visits a week': '2', 'Minutes a visit': '30' });
    await service(1).getByLabel('The authorization is known').check();
    await fill(1, {}, { 'Authorization number': 'SYN-SPEECH-1', 'Authorized from': '2026-10-12', 'Authorized to': '2027-10-11', 'Authorized units': '40' });
    await coordinator.button('Add service').click();
    await fill(2, { Service: 'occupational_therapy', 'The family\'s answer': 'declined', Where: 'community' },
      { 'Visits a week': '1', 'Minutes a visit': '45', 'Name of the place': 'Synthetic daycare' });
    await coordinator.accessible('plan form');
    await coordinator.screenshot('coordinator-plan-form');
    await page.route(`**/api/workspace/cases/${caseId}/plan/entries`, async route => {
      await route.fetch();
      await route.abort('connectionreset');
    }, { times: 1 });
    await coordinator.expecting(/ERR_CONNECTION_RESET/, () => coordinator.button('Send for approval').click());
    await coordinator.alert('The outcome is uncertain.');
    await coordinator.button('Send for approval').click();
    await coordinator.sees('The plan was sent.');
    assert.equal(sql('SELECT count(*) FROM plan_entry'), '1');
    assert.equal(services(), '');

    await supervisor.go('/queue');
    await review.getByRole('link', { name: `1 waiting, family plan of ${caseId}` }).click();
    // Opened under Documents already, so the decision is possible.
    await review.getByLabel('Your decision').selectOption('approved');
    await review.getByLabel('What you checked').fill('Outcomes, services and dates match the original');
    await supervisor.accessible('plan decision');
    await supervisor.screenshot('supervisor-plan');
    await supervisor.button('Record decision').click();
    await supervisor.sees('The plan is approved.');
    assert.equal(services(), 'speech 2x weekly 30 home SYN-SPEECH-1');
    await coordinator.go(`${root}/coordinator`);
    await page.getByText('SYN-SPEECH-1').first().waitFor();
    assert.equal(await page.getByText(/occupational/i).count(), 0);
    await coordinator.accessible('case with an entered plan');
    await coordinator.go(`${root}/plan`);
    await page.getByRole('cell', { name: 'Declined' }).waitFor();
    assert.equal(await coordinator.button('Enter the signed plan').count(), 0);
    // The offer is history now. It did not become a service.
    await page.getByText('these offers are not part of it').waitFor();
    assert.equal(await coordinator.button('Record an offer').count(), 0);
    await page.getByRole('button', { name: /^End offer of Synthetic Speech Agency/ }).click();
    await page.getByLabel('Why it no longer stands').selectOption('withdrawn');
    await page.getByLabel('What happened').fill('The therapist has no time left');
    await coordinator.accessible('end of an offer');
    await coordinator.button('End offer').click();
    await coordinator.sees('The offer was ended.');
    assert.equal(services(), 'speech 2x weekly 30 home SYN-SPEECH-1');
  });

  await run.check('consent: signed, refused and withdrawn answers, each saved once', async () => {
    const { page } = coordinator, review = supervisor.page;
    const caseId = sql(`SELECT id FROM "case" WHERE ei_number='SYN-EI-100'`), root = `/cases/${caseId}`;
    const consent = () => sql(`SELECT count(*)||' '||coalesce(max(version)::text,'-')||' '||count(revoked_at) FROM consent WHERE case_id='${caseId}'`);
    const loseAnswer = async (person, path, button) => {
      await person.page.route(path, async route => {
        await route.fetch();
        await route.abort('connectionreset');
      }, { times: 1 });
      await person.expecting(/ERR_CONNECTION_RESET/, () => person.button(button).click());
      await person.alert('The outcome is uncertain.');
      await person.button(button).click();
    };
    await coordinator.go(`${root}/consents`);
    await coordinator.sees('You need access to the consents of this case.');
    await admin.go('/admin/assignments');
    await admin.page.getByLabel('Exact case ID').fill(caseId);
    await admin.button('Open case').click();
    const access = admin.page.locator('[data-access-scope=consents]');
    await access.getByRole('button', { name: 'Grant to OSC-001' }).click();
    await admin.sees('Access granted to OSC-001.');
    await access.getByLabel('Supervisor').selectOption('DEMO-REVIEWER');
    await admin.button('Grant access', access).click();
    await admin.sees('Access granted to DEMO-REVIEWER.');
    await admin.accessible('consent assignments');

    await fileVerified(root, 'consent_form', 'Synthetic consent of Avery Example');
    await coordinator.go(`${root}/coordinator`);
    await page.getByRole('link', { name: 'Consent', exact: true }).click();
    await coordinator.button('Record a signed consent').click();
    await page.getByLabel('Service', { exact: true }).selectOption({ label: 'Speech therapy' });
    await page.getByLabel('Purpose', { exact: true }).selectOption('service_start');
    await page.getByText('Nobody may sign for this service and purpose yet.').waitFor();

    // The supervisor records who may decide, from the same form.
    await supervisor.go(`${root}/evidence`);
    const panel = review.locator('section').filter({ has: review.getByRole('heading', { name: 'Decision-makers' }) });
    await panel.getByText('Name a person from a document', { exact: true }).click();
    await panel.getByLabel('Document that names the person').selectOption({ label: 'Synthetic consent of Avery Example' });
    await panel.getByLabel('Full name, as the document shows it').fill('Avery Example');
    await panel.getByRole('button', { name: 'Name this person' }).click();
    await supervisor.sees('Avery Example is linked to this case.');
    await panel.getByText("Review a person's authority", { exact: true }).click();
    await panel.getByLabel('Person', { exact: true }).selectOption('PRN-001');
    await panel.getByLabel('Service', { exact: true }).selectOption({ index: 1 });
    await panel.getByLabel('Purpose', { exact: true }).selectOption({ label: 'starting the service' });
    await panel.getByRole('button', { name: 'Start review' }).click();
    await panel.getByLabel('Document', { exact: true }).selectOption({ index: 1 });
    await panel.getByLabel(/^Relationship to the child/).selectOption('parent');
    await panel.getByLabel('May this person decide?').selectOption('authorized');
    await panel.getByLabel('From this day').fill('2026-10-01');
    await panel.getByLabel('What you checked').fill('The synthetic form names the parent');
    await panel.getByRole('button', { name: 'Record decision' }).click();
    await supervisor.sees('Avery Example: your decision was recorded.');

    await coordinator.go(`${root}/consents`);
    await coordinator.button('Record a signed consent').click();
    await page.getByLabel('Signed form').selectOption({ label: 'Synthetic consent of Avery Example' });
    await page.getByLabel('Service', { exact: true }).selectOption({ label: 'Speech therapy' });
    await page.getByLabel('Purpose', { exact: true }).selectOption('service_start');
    await page.getByLabel('Who signed').selectOption({ label: 'Avery Example' });
    await page.getByLabel('Signed on').fill('2026-10-12');
    await page.getByLabel('Other recipients, one on each line').fill('Synthetic Speech Agency');
    await page.getByLabel('Service needs and schedule').check();
    await page.getByLabel('How it may be shared').selectOption('written');
    await coordinator.accessible('consent form');
    await coordinator.screenshot('coordinator-consent-form');
    await loseAnswer(coordinator, `**/api/workspace/cases/${caseId}/consents/entries`, 'Send for approval');
    await coordinator.sees('The consent was sent.');
    assert.equal(sql('SELECT count(*) FROM consent_entry'), '1');
    assert.equal(consent(), '0 - 0');

    await supervisor.go('/queue');
    await review.getByRole('link', { name: `1 waiting, consent of ${caseId}` }).click();
    await review.getByLabel('Your decision').selectOption('approved');
    await review.getByLabel('What you checked').fill('Signature, person and scope match the form');
    await supervisor.accessible('consent decision');
    await supervisor.screenshot('supervisor-consent');
    await supervisor.button('Record decision').click();
    await supervisor.sees('The consent is approved and counts now.');
    assert.equal(consent(), '1 1 0');

    // The family does not want video visits. That needs no form.
    await coordinator.go(`${root}/consents`);
    await page.getByText('Counts now').waitFor();
    await coordinator.button('Record a refusal').click();
    await page.getByLabel('Service', { exact: true }).selectOption({ label: 'Speech therapy' });
    await page.getByLabel('What the family refused').selectOption('telehealth');
    await page.getByLabel('The family said so on').fill('2026-10-12');
    await page.getByLabel('Who told you, and how').fill('Avery Example, by phone');
    await coordinator.accessible('refusal form');
    await loseAnswer(coordinator, `**/api/workspace/cases/${caseId}/consents/refusals`, 'Record refusal');
    await coordinator.sees('The refusal was recorded and counts now.');
    await page.getByText('Refused: video visits, speech therapy').waitFor();
    assert.equal(sql("SELECT count(*) FROM consent_entry WHERE answer='refused'"), '1');

    await page.getByRole('button', { name: /^Withdraw consent: starting the service/ }).click();
    await page.getByLabel('The family said so on').fill('2026-10-20');
    await page.getByLabel('Who told you, and how').fill('Avery Example, by phone');
    await coordinator.accessible('withdrawal form');
    await loseAnswer(coordinator, '**/withdrawals', 'Record withdrawal');
    await coordinator.sees('The consent no longer counts.');
    assert.equal(consent(), '2 2 1');
    assert.equal(await page.getByRole('button', { name: /^Withdraw consent/ }).count(), 0);
    await coordinator.accessible('answers of the family');
    await coordinator.screenshot('coordinator-consents');

    // A plan whose speech authorization was known has nothing to add.
    await coordinator.go(`${root}/plan`);
    await page.getByRole('heading', { name: 'Entered plans' }).waitFor();
    assert.equal(await coordinator.button('Add an authorization').count(), 0);
  });

  await run.check('authorization: entered after the plan, saved once and approved by another person', async () => {
    const { page } = coordinator, review = supervisor.page;
    const caseId = sql(`SELECT id FROM "case" WHERE ei_number='SYN-EI-100'`), root = `/cases/${caseId}`;
    // A second service of the same plan that waits for its authorization.
    sql(`INSERT INTO service(agency_id,id,case_id,plan_id,plan_version,discipline,frequency,duration_minutes,mode,location,status,created_by,created_at)
      SELECT agency_id,'SYN-LATE-PT',case_id,plan_id,plan_version,'physical_therapy','1x weekly',30,'home','home','accepted_no_first_visit','TEST',now()
      FROM service WHERE case_id='${caseId}' LIMIT 1`);
    await fileVerified(root, 'authorization', 'Synthetic authorization letter');

    await coordinator.go(`${root}/plan`);
    await page.getByText('No authorization yet: physical therapy.').waitFor();
    await coordinator.button('Add an authorization').click();
    await page.getByLabel('Authorization document').selectOption({ label: 'Synthetic authorization letter' });
    await page.getByLabel('Service', { exact: true }).selectOption({ label: 'Physical therapy' });
    await page.getByLabel('Authorization number').fill('SYN-PT-1');
    await page.getByLabel('Authorized from').fill('2026-10-12');
    await page.getByLabel('Authorized to').fill('2027-10-11');
    await page.getByLabel('Authorized units').fill('20');
    await coordinator.accessible('authorization form');
    await page.route(`**/api/workspace/cases/${caseId}/plan/authorizations`, async route => {
      await route.fetch();
      await route.abort('connectionreset');
    }, { times: 1 });
    await coordinator.expecting(/ERR_CONNECTION_RESET/, () => coordinator.button('Send for approval').click());
    await coordinator.alert('The outcome is uncertain.');
    await coordinator.button('Send for approval').click();
    await coordinator.sees('The authorization was sent.');
    assert.equal(sql('SELECT count(*) FROM authorization_entry'), '1');

    await supervisor.go('/queue');
    await review.getByRole('link', { name: `1 waiting, family plan of ${caseId}` }).click();
    await review.getByLabel('Your decision').selectOption('approved');
    await review.getByLabel('What you checked').fill('Number, dates and units match the letter');
    await supervisor.accessible('authorization decision');
    await supervisor.button('Record decision').click();
    await supervisor.sees('The authorization is approved.');
    assert.equal(sql("SELECT authorization_id FROM service WHERE id='SYN-LATE-PT'"), 'SYN-PT-1');
  });

  await run.check('plan changes: a reduction asked for, saved once, approved, and the authorization stays (T10)', async () => {
    const { page } = coordinator;
    const caseId = sql(`SELECT id FROM "case" WHERE ei_number='SYN-EI-100'`), root = `/cases/${caseId}`;
    const today = new Date().toLocaleDateString('en-CA');
    const speech = sql(`SELECT id FROM service WHERE case_id='${caseId}' AND discipline='speech'`);
    const authorized = () => sql(`SELECT coalesce(string_agg(to_jsonb(a)::text,';' ORDER BY id,version),'') FROM "authorization" a
      WHERE service_id IN (SELECT id FROM service WHERE case_id='${caseId}')`);
    const before = authorized(), services = sql(`SELECT string_agg(frequency,';' ORDER BY id) FROM service WHERE case_id='${caseId}'`);
    const request = page.locator('[data-change-request]');
    const step = async (action, reference = '', note = '') => {
      await request.getByRole('button', { name: new RegExp(`^${action}:`) }).click();
      await request.getByLabel('Date').fill(today);
      if (reference) await request.getByLabel(/^Reference/).fill(reference);
      if (note) await request.getByLabel(/^Note/).fill(note);
      await request.getByRole('button', { name: action, exact: true }).click();
    };

    await coordinator.go(`${root}/coordinator`);
    await page.getByRole('link', { name: 'Plan changes', exact: true }).click();
    await page.getByText('Current plan, version 1').waitFor();
    await coordinator.accessible('plan changes');
    await coordinator.button('Record a change request').click();
    await page.getByLabel('What should change').selectOption('frequency');
    await page.getByLabel('Service', { exact: true }).selectOption(speech);
    await page.getByLabel('Who asked, for example the parent').fill('Parent, Avery Synthetic');
    await page.getByLabel('Asked on').fill(today);
    await page.getByLabel('Why they ask').fill('Two visits a week are too tiring for the child');
    await page.getByLabel('What the child receives now').fill('Two speech visits a week at home');
    await page.getByLabel('What they ask for').fill('One speech visit a week');
    await page.getByLabel('Visits a week asked for').fill('1');
    await page.getByLabel('What matters most to the family').fill('Fewer visits during the winter');
    await page.getByLabel('Wanted from').fill(today);
    await coordinator.accessible('change request form');

    // The answer to the first save is lost. The request is recorded once.
    await page.route(`**/api/workspace/cases/${caseId}/changes/requests`, async route => {
      await route.fetch();
      await route.abort('connectionreset');
    }, { times: 1 });
    await coordinator.expecting(/ERR_CONNECTION_RESET/, () => coordinator.button('Record the request').click());
    await coordinator.alert('The outcome is uncertain.');
    await coordinator.button('Record the request').click();
    await coordinator.sees('The change request was recorded.');
    assert.equal(sql('SELECT count(*) FROM plan_change_request'), '1');

    await coordinator.go('/queue');
    await page.locator('[data-coordination-attention=plan_change_decision]').waitFor();
    await page.getByRole('link', { name: /Follow the plan change request/ }).click();
    await step('Record the submission', 'EIOD-SYN-1');
    await coordinator.sees('Submitted for review: recorded.');
    await step('Record the approval', 'EIOD-SYN-DEC-1');
    await coordinator.sees('Approved: recorded.');
    await request.getByText(/Nothing changes until the official plan and authorization are entered/).waitFor();
    await coordinator.accessible('approved change');
    assert.equal(authorized(), before);
    assert.equal(sql(`SELECT string_agg(frequency,';' ORDER BY id) FROM service WHERE case_id='${caseId}'`), services);
    await coordinator.screenshot('coordinator-plan-changes');

    await supervisor.go(`${root}/changes`);
    await supervisor.page.locator('[data-change-request]').getByText('Approved', { exact: true }).waitFor();
    assert.equal(await supervisor.page.locator('form').count(), 0);
    await supervisor.accessible('plan changes of the supervisor');
  });

  const pdf = text => ({ name: 'packet.pdf', mimeType: 'application/pdf', buffer: Buffer.from(`%PDF-1.7\n${text}`) });
  const item = (person, kind) => person.page.locator(`[data-packet-item=${kind}]`);
  const file = async (kind, text, button = /^File: /) => {
    await item(evaluator, kind).getByRole('button', { name: button }).click();
    await item(evaluator, kind).getByLabel(/: file$/).setInputFiles(pdf(text));
    await item(evaluator, kind).getByRole('button', { name: 'File document' }).click();
  };
  const verify = async (kind, checked) => {
    const card = item(supervisor, kind), review = supervisor.page;
    assert.equal(await card.getByRole('button', { name: 'Record decision' }).isDisabled(), true);
    await Promise.all([review.waitForEvent('download'), card.getByRole('button', { name: /^Open original/ }).click()]);
    await card.getByLabel(/^Is this the right document/).selectOption('verified');
    await card.getByLabel('What you checked').fill(checked);
    await card.getByRole('button', { name: 'Record decision' }).click();
    await card.getByText('Verified', { exact: true }).waitFor();
  };

  await run.check('evaluation packet: filed once, decided by another person, and a corrected report starts again', async () => {
    const { page } = evaluator, review = supervisor.page;
    const caseId = sql(`SELECT id FROM "case" WHERE ei_number='SYN-EI-100'`), root = `/cases/${caseId}`;

    await admin.go('/admin/assignments');
    await admin.page.getByLabel('Exact case ID').fill(caseId);
    await admin.button('Open case').click();
    for (const [scope, label] of [['evaluation', 'Evaluator'], ['consents', 'Supervisor or evaluator']]) {
      const access = admin.page.locator(`[data-access-scope=${scope}]`);
      await access.getByLabel(label).selectOption('M16-EVAL');
      await admin.button('Grant access', access).click();
      await access.getByText(/^M16-EVAL since /).waitFor();
    }

    await evaluator.go('/queue');
    await page.getByRole('link', { name: `Open evaluation ${caseId}` }).click();
    await page.getByRole('link', { name: 'Evaluation packet', exact: true }).click();
    await item(evaluator, 'mde_submission_checklist').getByText('Not filed yet').waitFor();
    await evaluator.accessible('empty packet');

    // The answer to the first save is lost. The checklist is filed once.
    await page.route(`**/api/workspace/cases/${caseId}/packet/documents`, async route => {
      await route.fetch();
      await route.abort('connectionreset');
    }, { times: 1 });
    await evaluator.expecting(/ERR_CONNECTION_RESET/, () => file('mde_submission_checklist', 'Synthetic checklist'));
    await evaluator.alert('The outcome is uncertain.');
    await evaluator.accessible('packet filing form');
    await evaluator.button('File document').click();
    await evaluator.sees('Submission checklist: filed. A supervisor must verify it.');
    assert.equal(sql('SELECT count(*) FROM mde_packet_intake'), '1');
    await file('mde_signed_evaluation_consent', 'Synthetic evaluation consent');
    await evaluator.sees('Signed evaluation consent: filed.');
    await file('mde_report', 'Synthetic report');
    await evaluator.sees('Evaluation report: filed.');

    await supervisor.go('/queue');
    await review.getByRole('link', { name: `3 waiting, evaluation packet of ${caseId}` }).click();
    await verify('mde_submission_checklist', 'The checklist names the child and is complete');
    const delay = item(supervisor, 'mde_delay_documentation');
    await delay.getByLabel(/is it needed\?$/).selectOption('not_applicable');
    await delay.getByLabel('Why, according to the checklist').fill('The checklist shows no delay');
    await supervisor.accessible('packet decisions');
    await supervisor.screenshot('supervisor-packet');
    await delay.getByRole('button', { name: 'Record whether it is needed' }).click();
    await delay.getByText('Not needed', { exact: true }).waitFor();
    await verify('mde_signed_evaluation_consent', 'Signature and date are on the form');
    await verify('mde_report', 'The report names the child and is signed');

    // EI-05: the corrected report does not inherit the decision on the first one.
    await page.reload();
    await item(evaluator, 'mde_report').getByText('Verified', { exact: true }).waitFor();
    await file('mde_report', 'Synthetic corrected report', /^File a new version: /);
    await item(evaluator, 'mde_report').getByText('Waiting for a supervisor', { exact: true }).waitFor();
    await item(evaluator, 'mde_report').getByText('History').click();
    await item(evaluator, 'mde_report').getByText(/^Replaced by a newer version\./).waitFor();
    await evaluator.accessible('packet with a new version');
    await evaluator.screenshot('evaluator-packet');
    assert.equal(sql("SELECT count(*)||' '||count(r.intake_id) FROM mde_packet_intake p LEFT JOIN mde_packet_review r ON r.intake_id=p.id"), '4 3');

    // The coordinator files on the same page and does not see the evaluation itself.
    await coordinator.go(`${root}/coordinator`);
    await coordinator.page.getByRole('link', { name: 'Evaluation packet', exact: true }).click();
    await item(coordinator, 'mde_eihub_summary').getByRole('button', { name: /^File: / }).click();
    await item(coordinator, 'mde_eihub_summary').getByLabel(/: file$/).setInputFiles(pdf('Synthetic EI-Hub summary'));
    await item(coordinator, 'mde_eihub_summary').getByRole('button', { name: 'File document' }).click();
    await coordinator.sees('EI-Hub summary report: filed. A supervisor must verify it.');
    await coordinator.accessible('packet of the coordinator');
  });

  await run.check('team and findings: recorded once by the supervisor who verified, and a conclusion opens nothing', async () => {
    const { page } = supervisor;
    const caseId = sql(`SELECT id FROM "case" WHERE ei_number='SYN-EI-100'`), root = `/cases/${caseId}`;
    const part = (person, name) => person.page.locator(`[data-finding=${name}]`);
    const choose = (where, label, value) => where.getByLabel(label, { exact: true }).selectOption(value);
    const write = (where, label, value) => where.getByLabel(label, { exact: true }).fill(value);
    const effects = () => sql(`SELECT (SELECT count(*) FROM plan)||' '||(SELECT count(*) FROM "authorization")`);
    const before = effects();

    await evaluator.go(`${root}/packet`);
    for (const kind of ['evaluation_team_plan', 'evaluation_access_plan', 'mde_family_assessment']) {
      await file(kind, `Synthetic ${kind}`);
      await item(evaluator, kind).getByText('Waiting for a supervisor', { exact: true }).waitFor();
    }
    await supervisor.go(`${root}/packet`);
    for (const kind of ['evaluation_team_plan', 'evaluation_access_plan', 'mde_family_assessment', 'mde_report'])
      await verify(kind, 'The document names the child and is complete');

    await supervisor.go('/queue');
    await page.getByRole('link', { name: `4 waiting, team and findings of ${caseId}` }).click();
    const team = part(supervisor, 'team');
    await part(supervisor, 'access').getByText('Record the evaluation team first.').waitFor();
    await team.getByLabel('Speech and language').check();
    await choose(team, 'Discipline of M16-EVAL', 'speech');
    await write(team, 'Where the plan shows the qualification of M16-EVAL', 'Team plan, page 1');
    await write(team, 'What you checked', 'The plan names one evaluator for speech');
    await supervisor.accessible('team and findings forms');

    // The answer to the first save is lost. The team is recorded once.
    await page.route(`**/api/workspace/cases/${caseId}/findings/team`, async route => {
      await route.fetch();
      await route.abort('connectionreset');
    }, { times: 1 });
    await supervisor.expecting(/ERR_CONNECTION_RESET/, () => supervisor.button('Record the team').click());
    await supervisor.alert('The outcome is uncertain.');
    await supervisor.button('Record the team').click();
    await supervisor.sees('The team was recorded.');
    assert.equal(sql('SELECT count(*) FROM evaluation_team_record'), '1');

    const access = part(supervisor, 'access');
    await write(access, 'Language of the family', 'English');
    await write(access, 'Language of the evaluation', 'English');
    await write(access, 'Where the plan names the languages', 'Page 1');
    await choose(access, 'Is an interpreter needed?', 'not_required');
    await write(access, 'Where the plan covers the interpreter', 'Page 1');
    await choose(access, 'Is a specialist needed?', 'not_required');
    await write(access, 'Where the plan covers the specialist', 'Page 2');
    await choose(access, 'Can the evaluation take place as planned?', 'confirmed');
    await write(access, 'Where the plan shows this', 'Page 2');
    await write(access, 'What you checked', 'Both languages are the same');
    await supervisor.button('Record language and access').click();
    await supervisor.sees('Language and access were recorded.');

    const choice = part(supervisor, 'familyChoice');
    await choose(choice, 'What the document shows', 'declined');
    await write(choice, 'What you checked', 'The parent signed that they decline');
    await supervisor.button("Record the family's choice").click();
    await supervisor.sees("The family's choice was recorded.");

    const fillAll = async (name, labels) => {
      for (const label of labels) {
        await choose(part(supervisor, name), `${label}: what does the report show?`, 'verified');
        await write(part(supervisor, name), `${label}: what you read`, `Described on page 3 of the report`);
      }
    };
    await fillAll('domains', ['Physical', 'Cognitive', 'Communication', 'Social-emotional', 'Adaptive']);
    await supervisor.button('Record the domains').click();
    await supervisor.sees('The domains were recorded.');
    await fillAll('sources', ['What the family reported', 'What the evaluators observed', 'What was measured', 'How a qualified person interpreted it']);
    await write(part(supervisor, 'sources'), 'Instrument', 'Synthetic scale');
    await write(part(supervisor, 'sources'), 'Unit of the result', 'Points');
    await supervisor.button('Record the sources').click();
    await supervisor.sees('The sources were recorded.');

    // EI-04: the team found the child eligible, and that opens no service and no authorization.
    const conclusion = part(supervisor, 'conclusion');
    await choose(conclusion, 'What did the team conclude?', 'eligible');
    await choose(conclusion, 'Does the report support it?', 'verified');
    await write(conclusion, 'What you checked', 'The team signed the conclusion');
    await supervisor.button('Record the conclusion').click();
    await supervisor.sees('The conclusion was recorded.');
    await conclusion.getByText('Eligible.').waitFor();
    assert.equal(effects(), before);
    await supervisor.accessible('recorded findings');
    await supervisor.screenshot('supervisor-findings');

    await evaluator.go(`${root}/evaluation`);
    await evaluator.page.getByRole('link', { name: 'Team and findings', exact: true }).click();
    await part(evaluator, 'conclusion').getByText('Eligible.').waitFor();
    assert.equal(await evaluator.page.locator('form').count(), 0);
    await evaluator.accessible('findings of the evaluator');
    await coordinator.go(`${root}/findings`);
    await coordinator.alert('Evaluator or supervisor access required.');
  });

  await run.check('evaluation visits and reports: two cancelled and one uncertain visit, and two birth dates', async () => {
    const caseId = sql(`SELECT id FROM "case" WHERE ei_number='SYN-EI-100'`), root = `/cases/${caseId}`;
    const local = days => {
      const at = new Date(Date.now() + days * 86_400_000), two = value => String(value).padStart(2, '0');
      return `${at.getFullYear()}-${two(at.getMonth() + 1)}-${two(at.getDate())}T${two(at.getHours())}:00`;
    };
    const visit = (person, index) => person.page.locator('[data-visit]').nth(index);
    const plan = async (days, minutes = '90') => {
      await coordinator.page.getByLabel('Starts at (your time)').fill(local(days));
      await coordinator.page.getByLabel('Planned minutes').fill(minutes);
      await coordinator.page.getByLabel('Where').selectOption('home');
      await coordinator.page.getByLabel('Evaluator', { exact: true }).selectOption('M16-EVAL');
    };

    await coordinator.go(`${root}/coordinator`);
    await coordinator.page.getByRole('link', { name: 'Evaluation visits', exact: true }).click();
    await coordinator.sees('No visit is planned yet.');
    await coordinator.accessible('empty visits');

    // The answer to the first save is lost. The visit is planned once.
    await plan(-1);
    await coordinator.page.route(`**/api/workspace/cases/${caseId}/visits`, async route => {
      if (route.request().method() !== 'POST') return route.continue();
      await route.fetch();
      await route.abort('connectionreset');
    }, { times: 1 });
    await coordinator.expecting(/ERR_CONNECTION_RESET/, () => coordinator.button('Plan the visit').click());
    await coordinator.alert('The outcome is uncertain.');
    await coordinator.button('Plan the visit').click();
    await coordinator.sees('The visit was planned.');
    assert.equal(sql('SELECT count(*) FROM evaluation_visit'), '1');
    for (const days of [3, 4]) {
      await plan(days);
      await coordinator.button('Plan the visit').click();
      await coordinator.sees('The visit was planned.');
    }
    for (const index of [0, 1]) {
      await visit(coordinator, index).getByRole('button', { name: /^Cancelled: / }).click();
      await visit(coordinator, index).getByLabel('Who cancelled').selectOption('family');
      await visit(coordinator, index).getByLabel('Why, and how you learned it').fill('The parent called to move the visit');
      await coordinator.accessible('visit cancellation form');
      await coordinator.button('Record the cancellation').click();
      await coordinator.sees('The cancellation was recorded.');
    }
    // EI-03: two cancelled visits and one uncertain visit count as two cancellations.
    await coordinator.page.locator('[data-visit-counts]').getByText('0 planned · 0 completed · 2 cancelled · 1 uncertain').waitFor();
    assert.equal(await coordinator.page.getByRole('heading', { name: 'Report details' }).count(), 0);
    await coordinator.accessible('visits of the coordinator');
    await coordinator.screenshot('coordinator-visits');

    // Two reports state different birth dates. EISC names both and changes neither.
    await evaluator.go(`${root}/packet`);
    await file('mde_summary', 'Synthetic summary');
    await evaluator.sees('Evaluation summary: filed.');
    await evaluator.page.getByRole('link', { name: 'Visits and reports', exact: true }).click();
    await visit(evaluator, 2).getByText('Uncertain.').waitFor();
    const details = async (index, birth) => {
      const report = evaluator.page.locator('[data-report]').nth(index);
      await report.getByLabel('Name of the child').fill('Rowan Synthetic');
      await report.getByLabel('Birth date').fill(birth);
      await report.getByLabel('Date of the evaluation').fill('2026-10-20');
      await report.getByRole('button', { name: 'Add a result' }).click();
      await report.getByLabel('Domain of result 1').selectOption('communication');
      await report.getByLabel('Instrument of result 1').fill('Synthetic scale');
      await report.getByLabel('Unit of result 1').fill('Standard score');
      await evaluator.accessible('report details form');
      await report.getByRole('button', { name: 'Save the report details' }).click();
      await evaluator.sees('The report details were saved.');
    };
    await details(0, '2025-03-10');
    await details(1, '2025-04-10');
    const flag = evaluator.page.locator('[data-flag=birth_date]');
    await flag.getByText('2025-03-10').waitFor();
    await flag.getByText('2025-04-10').waitFor();
    assert.equal(await evaluator.page.locator('[data-flag]').count(), 1);
    assert.equal(sql("SELECT count(*) FROM evaluation_report_detail WHERE birth_date IN ('2025-03-10','2025-04-10')"), '2');
    await evaluator.accessible('reports that disagree');
    await evaluator.screenshot('evaluator-visits');
  });

  await run.check('submission and delivery: four events, and each version reaches the parent on its own', async () => {
    const { page } = coordinator;
    const caseId = sql(`SELECT id FROM "case" WHERE ei_number='SYN-EI-100'`), root = `/cases/${caseId}`;
    const today = new Date().toLocaleDateString('en-CA');
    const version = number => page.locator(`[data-report-version="${number}"]`);
    const open = page.locator('[data-open-deliveries]');
    const step = async (number, action, reference, note = '') => {
      await version(number).getByRole('button', { name: `${action}: report version ${number}` }).click();
      await version(number).getByLabel('Date').fill(today);
      await version(number).getByLabel(/^Reference/).fill(reference);
      if (note) await version(number).getByLabel(/^(What has to change|Note)/).fill(note);
      await version(number).getByRole('button', { name: action, exact: true }).click();
    };
    const deliver = async number => {
      await version(number).getByRole('button', { name: `Record sending: report version ${number}` }).click();
      await version(number).getByLabel('Sent on').fill(today);
      await version(number).getByLabel('How').selectOption('mail');
      await version(number).getByLabel('Parent or caregiver').fill('Avery Synthetic');
      await version(number).getByLabel('What was sent').fill('The evaluation report and its summary');
      await coordinator.accessible('delivery form');
      await coordinator.button('Record that it was sent').click();
      await coordinator.sees('The delivery was recorded.');
      await version(number).getByRole('button', { name: `Record the receipt: report version ${number}` }).click();
      await version(number).getByLabel('Received on').fill(today);
      await version(number).getByLabel('How you know they received it').fill('The parent confirmed by phone');
      await coordinator.button('Record that it was received').click();
      await coordinator.sees('The receipt was recorded.');
    };
    const authorizations = sql('SELECT count(*) FROM "authorization"');

    await coordinator.go(`${root}/coordinator`);
    await page.getByRole('link', { name: 'Report submission', exact: true }).click();
    await open.getByText('2 verified versions have not reached the parent yet.').waitFor();
    await coordinator.accessible('submission of two versions');

    // EI-05: the receipt of version 1 does not close the delivery of version 2.
    await deliver(1);
    await open.getByText('1 verified version has not reached the parent yet.').waitFor();
    await version(2).getByText(/^Open:/).waitFor();

    // The answer to the first save is lost. The submission is recorded once.
    await version(2).getByRole('button', { name: 'Record the submission: report version 2' }).click();
    await version(2).getByLabel('Date').fill(today);
    await version(2).getByLabel(/^Reference/).fill('EIO-SYN-1');
    await page.route(`**/api/workspace/cases/${caseId}/submission/events`, async route => {
      await route.fetch();
      await route.abort('connectionreset');
    }, { times: 1 });
    await coordinator.expecting(/ERR_CONNECTION_RESET/, () => coordinator.button('Record the submission').click());
    await coordinator.alert('The outcome is uncertain.');
    await coordinator.button('Record the submission').click();
    await coordinator.sees('Submitted: recorded.');
    assert.equal(sql('SELECT count(*) FROM evaluation_submission_event'), '1');
    await step(2, 'Record the acceptance', 'EIO-SYN-2');
    await coordinator.sees('Accepted: recorded.');
    await step(2, 'Record the distribution', 'EIO-SYN-3');
    await coordinator.sees('Distributed: recorded.');
    await deliver(2);
    await open.getByText('Every verified version reached the parent.').waitFor();
    assert.equal(sql('SELECT count(*) FROM "authorization"'), authorizations);
    await coordinator.accessible('submission and delivery');
    await coordinator.screenshot('coordinator-submission');

    await supervisor.go(`${root}/submission`);
    await supervisor.page.locator('[data-report-version="2"]').getByText('Distributed', { exact: true }).waitFor();
    assert.equal(await supervisor.page.locator('form').count(), 0);
    await supervisor.accessible('submission of the supervisor');
  });

  await run.check('facts before a call: verified, reported and limits', async () => {
    const { page } = coordinator;
    const caseId = sql(`SELECT id FROM "case" WHERE ei_number='SYN-EI-100'`);
    await coordinator.go(`/cases/${caseId}/coordinator`);
    const facts = page.getByRole('table', { name: 'Facts before a call' });
    const row = text => facts.getByRole('row').filter({ hasText: text });
    await row('Signed on 2026-10-12').getByText(/^Verified by DEMO-REVIEWER, /).waitFor();
    // An answer by phone counts at once, but nobody verified it.
    for (const answer of ['Refused on 2026-10-12: video visits. This counts now.', 'Withdrawn on 2026-10-20: starting the service. This counts now.'])
      await row(answer).getByText(/^Not verified\. Reported by OSC-001, /).waitFor();
    assert.equal(await facts.locator('[data-proof=verified]').count(), 1);
    await coordinator.accessible('facts before a call');
    await coordinator.screenshot('coordinator-call-facts');

    // A supervisor verified the speech visit in an earlier step. The seeded visit was never verified in EISC.
    await coordinator.go('/cases/DEMO-001/coordinator');
    await row('Start of speech therapy').getByText(/^Verified by DEMO-REVIEWER, /).waitFor();
    await row('Start of special instruction').getByText(/^Not verified\. Reported by /).waitFor();
    await coordinator.accessible('facts of the seeded case');
  });

  await run.check('official change: entered from verified documents, compared by a supervisor, and only then in effect (T10)', async () => {
    const { page } = coordinator, review = supervisor.page;
    const caseId = sql(`SELECT id FROM "case" WHERE ei_number='SYN-EI-100'`), root = `/cases/${caseId}`;
    const today = new Date().toLocaleDateString('en-CA');
    const speech = sql(`SELECT id FROM service WHERE case_id='${caseId}' AND discipline='speech'`);
    const authorized = () => sql(`SELECT count(*)||' '||max(version) FROM "authorization" WHERE service_id='${speech}'`);
    const before = authorized();
    await fileVerified(root, 'family_plan', 'Synthetic official plan, version 2');
    await fileVerified(root, 'authorization', 'Synthetic official authorization');

    await coordinator.go(`${root}/changes`);
    const request = page.locator('[data-change-request]');
    await request.getByRole('button', { name: /^Enter the official change:/ }).click();
    await request.getByLabel('Official plan, verified').selectOption({ label: 'Synthetic official plan, version 2' });
    await request.getByLabel('Official authorization, verified').selectOption({ label: 'Synthetic official authorization' });
    await request.getByLabel('In effect from').fill(today);
    await request.getByLabel('Frequency as written, such as 1x weekly').fill('1x weekly');
    await request.getByLabel('Units authorized').fill('24');
    await coordinator.accessible('official change form');
    await page.route(`**/api/workspace/cases/${caseId}/changes/requests/*/official`, async route => {
      await route.fetch();
      await route.abort('connectionreset');
    }, { times: 1 });
    await coordinator.expecting(/ERR_CONNECTION_RESET/, () => coordinator.button('Enter the official change').click());
    await coordinator.alert('The outcome is uncertain.');
    await coordinator.button('Enter the official change').click();
    await coordinator.sees('The official change was entered. A supervisor compares it next.');
    assert.equal(sql('SELECT count(*) FROM plan_change_official'), '1');
    assert.equal(authorized(), before);

    // The speech consent was withdrawn in the consent step, so the supervisor sees it and rejects the change.
    // The supervisor opened both originals when verifying them, so the decision is open at once.
    const decide = async (decision, checked, notice) => {
      await supervisor.go('/queue');
      await review.getByRole('link', { name: `1 waiting, plan changes of ${caseId}` }).click();
      for (const label of ['Synthetic official plan, version 2', 'Synthetic official authorization'])
        await Promise.all([review.waitForEvent('download'), review.getByRole('button', { name: `Open original of ${label}` }).click()]);
      await review.getByLabel('Your decision').selectOption(decision);
      await review.getByLabel('What you checked').fill(checked);
      await supervisor.accessible(`official change ${decision}`);
      await supervisor.button('Record decision').click();
      await supervisor.sees(notice);
    };
    await supervisor.go(`${root}/changes`);
    await review.locator('[data-official-change]').getByText('The family has no signed consent for this service that counts today.').waitFor();
    await decide('rejected', 'The consent for speech was withdrawn', 'The official change was rejected. The coordinator can enter it again.');
    assert.equal(authorized(), before);

    // The family signs speech consent again (entered as in the consent step), and the coordinator enters the change again.
    sql(`INSERT INTO consent SELECT (jsonb_populate_record(c,jsonb_build_object('id','SYN-CONSENT-AGAIN','version',1,'revoked_at',null,
      'signed_at',now()))).* FROM consent c WHERE case_id='${caseId}' AND version=1 LIMIT 1`);
    await coordinator.go(`${root}/changes`);
    await request.getByRole('button', { name: /^Enter the official change:/ }).click();
    await request.getByLabel('Official plan, verified').selectOption({ label: 'Synthetic official plan, version 2' });
    await request.getByLabel('Official authorization, verified').selectOption({ label: 'Synthetic official authorization' });
    await request.getByLabel('In effect from').fill(today);
    await request.getByLabel('Frequency as written, such as 1x weekly').fill('1x weekly');
    await request.getByLabel('Units authorized').fill('24');
    await coordinator.button('Enter the official change').click();
    await coordinator.sees('The official change was entered. A supervisor compares it next.');
    await supervisor.go(`${root}/changes`);
    await review.locator('[data-official-change]').getByText('It matches the request, and the signed consent counts.').waitFor();
    await decide('approved', 'Both originals match the request and the consent', 'The official change is approved. It is put in effect on or after its date.');
    assert.equal(authorized(), before);

    await coordinator.go('/queue');
    await page.getByRole('link', { name: /Put the approved plan change in effect/ }).click();
    await coordinator.button(/^Put the change in effect:/).click();
    await coordinator.sees('The change is in effect. The plan has a new version.');
    await page.getByText('Current plan, version 2').waitFor();
    assert.equal(sql(`SELECT frequency||' '||authorization_version FROM service WHERE id='${speech}'`), '1x weekly 2');
    await coordinator.accessible('change in effect');
    await coordinator.screenshot('coordinator-official-change');

    // Before a call, plan version 2 counts as verified by the supervisor who approved it.
    await coordinator.go(`${root}/coordinator`);
    await page.getByRole('table', { name: 'Facts before a call' }).getByRole('row').filter({ hasText: `In effect from ${today}` })
      .getByText(/^Verified by DEMO-REVIEWER, /).waitFor();
  });

  await run.check('follow-up: a withdrawn consent asks for its follow-up the same day, a report and a review are recorded', async () => {
    const { page } = coordinator, review = supervisor.page;
    const caseId = sql(`SELECT id FROM "case" WHERE ei_number='SYN-EI-100'`), root = `/cases/${caseId}`;
    const today = new Date().toLocaleDateString('en-CA');
    const speech = sql(`SELECT id FROM service WHERE case_id='${caseId}' AND discipline='speech'`);

    // The speech consent was withdrawn in the consent step. The queue asks to follow up, for speech only.
    await coordinator.go('/queue');
    const item = page.locator(`[data-coordination-attention=consent_withdrawn]`);
    await item.first().waitFor();
    assert.equal(await item.count(), 1);
    await page.getByRole('link', { name: `Open case ${caseId} for Follow up on the withdrawn consent (${speech})` }).click();
    const withdrawal = page.locator('[data-withdrawal]');
    await withdrawal.getByText('Follow up today.').waitFor();
    await coordinator.accessible('reviews and follow-up');
    await withdrawal.getByRole('button', { name: /^Record the follow-up:/ }).click();
    await withdrawal.getByLabel('Done on').fill(today);
    await withdrawal.getByLabel('The provider was told').check();
    await withdrawal.getByLabel('Visits were stopped').check();
    await withdrawal.getByLabel('Note on the next steps').fill('Visits wait until the family signs again');
    await coordinator.accessible('withdrawal follow-up form');
    await page.route(`**/api/workspace/cases/${caseId}/follow-up/withdrawals/*`, async route => {
      await route.fetch();
      await route.abort('connectionreset');
    }, { times: 1 });
    await coordinator.expecting(/ERR_CONNECTION_RESET/, () => coordinator.button('Record the follow-up').click());
    await coordinator.alert('The outcome is uncertain.');
    await coordinator.button('Record the follow-up').click();
    await coordinator.sees('The follow-up was recorded.');
    assert.equal(sql(`SELECT count(*) FROM consent_withdrawal_follow_up WHERE case_id='${caseId}'`), '1');

    // A progress report is asked for, and the yearly review is booked.
    await coordinator.button('Ask for a progress report').click();
    await page.getByLabel('Service', { exact: true }).selectOption({ label: 'Speech therapy' });
    await page.getByLabel('Asked of, such as the provider agency').fill('Synthetic Speech Agency');
    await page.getByLabel('Asked on').fill(today);
    await page.getByLabel('What it is for').fill('For the six-month review');
    await coordinator.button('Record the request').click();
    await coordinator.sees('The request for a progress report was recorded.');
    const yearly = page.locator('[data-plan-review=annual]');
    await yearly.getByRole('button', { name: /^Book the review:/ }).click();
    await yearly.getByLabel('Meeting date').fill(sql(`SELECT (effective_to-14)::text FROM plan WHERE case_id='${caseId}' ORDER BY version DESC LIMIT 1`));
    await coordinator.button('Book the review').click();
    await coordinator.sees('Yearly review: booked.');
    await coordinator.accessible('booked review');
    await coordinator.screenshot('coordinator-follow-up');
    await coordinator.go('/queue');
    assert.equal(await page.locator('[data-coordination-attention=consent_withdrawn]').count(), 0);

    await supervisor.go(`${root}/follow-up`);
    await review.locator('[data-plan-review=annual]').getByText('Booked.', { exact: false }).waitFor();
    assert.equal(await review.locator('form').count(), 0);
    await supervisor.accessible('reviews of the supervisor');
  });

  await run.check('supplemental evaluation: no due date until its own authorization is approved, then 30 days from that date (EI-12)', async () => {
    const { page } = coordinator, review = supervisor.page;
    const caseId = sql(`SELECT id FROM "case" WHERE ei_number='SYN-EI-100'`), root = `/cases/${caseId}`;
    const today = new Date().toLocaleDateString('en-CA');
    const due = new Date(Date.now() + 30 * 86400000).toLocaleDateString('en-CA');
    await coordinator.go(`${root}/changes`);
    await coordinator.button('Record a change request').click();
    await page.getByLabel('What should change').selectOption('supplemental_evaluation');
    await page.getByLabel('Evaluation of').selectOption('occupational_therapy');
    await page.getByLabel('Who asked, for example the parent').fill('Pediatrician, by prescription');
    await page.getByLabel('Asked on').fill(today);
    await page.getByLabel('Why they ask').fill('Concern about fine motor skills');
    await page.getByLabel('What the child receives now').fill('Speech visits at home');
    await page.getByLabel('What they ask for').fill('A supplemental occupational therapy evaluation');
    await page.getByLabel('What matters most to the family').fill('Help with feeding and grasping');
    await page.getByLabel('Wanted from').fill(today);
    await coordinator.button('Record the request').click();
    await coordinator.sees('The change request was recorded.');
    const evaluation = page.locator('[data-supplemental]');
    await evaluation.getByText('No due date yet.').waitFor();

    // The justification is reported. It starts no clock.
    await evaluation.getByRole('button', { name: /^Record that the justification was reported:/ }).click();
    await evaluation.getByLabel('Reported on').fill(today);
    await evaluation.getByLabel('Who reported it, and where it is').fill('The service lead says it is in EI-Hub');
    await coordinator.button('Record that the justification was reported').click();
    await coordinator.sees('Justification reported: recorded.');
    await evaluation.getByText('No due date yet.').waitFor();
    await coordinator.go('/queue');
    assert.equal(await page.getByRole('link', { name: /Complete the supplemental evaluation/ }).count(), 0);

    // Its own authorization, from the verified letter; the answer to the first save is lost.
    await fileVerified(root, 'authorization', 'Synthetic OT evaluation authorization');
    await coordinator.go(`${root}/changes`);
    await evaluation.getByRole('button', { name: /^Enter the authorization:/ }).click();
    await evaluation.getByLabel('Authorization letter, verified').selectOption({ label: 'Synthetic OT evaluation authorization' });
    await evaluation.getByLabel('Authorization number').fill('SUPP-OT-1');
    await evaluation.getByLabel('Date of the authorization').fill(today);
    await coordinator.accessible('supplemental authorization form');
    await page.route(`**/api/workspace/cases/${caseId}/changes/requests/*/supplemental/authorization`, async route => {
      await route.fetch();
      await route.abort('connectionreset');
    }, { times: 1 });
    await coordinator.expecting(/ERR_CONNECTION_RESET/, () => coordinator.button('Enter the authorization').click());
    await coordinator.alert('The outcome is uncertain.');
    await coordinator.button('Enter the authorization').click();
    await coordinator.sees('The authorization was entered. A supervisor compares it with the letter next.');
    assert.equal(sql('SELECT count(*) FROM supplemental_authorization'), '1');
    await evaluation.getByText('No due date yet.').waitFor();

    await supervisor.go(`${root}/changes`);
    const pending = review.locator('[data-supplemental]');
    await Promise.all([review.waitForEvent('download'),
      pending.getByRole('button', { name: 'Open original of Synthetic OT evaluation authorization' }).click()]);
    await pending.getByLabel('Your decision').selectOption('approved');
    await pending.getByLabel('What you checked').fill('The letter authorizes the OT evaluation today');
    await supervisor.accessible('supplemental authorization decision');
    await supervisor.button('Record decision').click();
    await supervisor.sees('The authorization is approved. The 30 days of the evaluation start from its date.');

    await coordinator.go('/queue');
    await page.getByRole('link', { name: /Complete the supplemental evaluation/ }).click();
    await page.locator('[data-supplemental]').getByText(`Due ${due}.`).waitFor();
    await coordinator.accessible('supplemental evaluation authorized');
    await coordinator.screenshot('coordinator-supplemental-evaluation');
  });

  await run.check('evaluation claims: one claim saved once, the other not yet completed, and each hold names who acts', async () => {
    const { page } = biller;
    const caseId = sql(`SELECT id FROM "case" WHERE ei_number='SYN-EI-100'`), root = `/cases/${caseId}`;
    const today = new Date().toLocaleDateString('en-CA');

    // The supplemental evaluation is booked and done.
    await coordinator.go(`${root}/changes`);
    const evaluation = coordinator.page.locator('[data-supplemental]');
    for (const [label, date, detail, text, done] of [
      ['Record the appointment', 'Appointment on', 'Who evaluates, and where', 'Synthetic evaluator at home', 'Appointment'],
      ['Record that the evaluation was done', 'Done on', 'What happens next', 'The report goes to the team', 'Evaluation done']]) {
      await evaluation.getByRole('button', { name: new RegExp(`^${label}:`) }).click();
      await evaluation.getByLabel(date).fill(today);
      await evaluation.getByLabel(detail).fill(text);
      await coordinator.button(label).click();
      await coordinator.sees(`${done}: recorded.`);
    }

    await biller.expecting(refused(403, '/claims'), () => biller.go(`${root}/claims`));
    await biller.sees('You need billing access, or the billing review, of this case.');
    await admin.go('/admin/assignments');
    await admin.page.getByLabel('Exact case ID').fill(caseId);
    await admin.button('Open case').click();
    const access = admin.page.locator('[data-access-scope=billing]');
    await access.getByLabel('Biller').selectOption('DEMO-BILLER');
    await admin.button('Grant access', access).click();
    await admin.sees('Access granted to DEMO-BILLER.');

    // The core evaluation has no completed visit, so it cannot be claimed yet.
    await biller.go(`${root}/claims`);
    await page.locator('[data-evaluation=core]').getByText('Not completed yet.').waitFor();
    await biller.accessible('evaluation claims');
    const supplemental = page.locator('[data-evaluation]:not([data-evaluation=core])');
    await supplemental.getByRole('button', { name: /^Open a claim: supplemental evaluation/ }).click();
    await supplemental.getByLabel('Evaluator who did it').selectOption('M16-EVAL');
    await biller.accessible('evaluation claim form');
    // The answer to the first save is lost. The claim is opened once.
    await page.route(`**/api/workspace/cases/${caseId}/claims/evaluations`, async route => {
      await route.fetch();
      await route.abort('connectionreset');
    }, { times: 1 });
    await biller.expecting(/ERR_CONNECTION_RESET/, () => biller.button('Open the claim').click());
    await biller.alert('The outcome is uncertain.');
    await biller.button('Open the claim').click();
    await biller.sees('The claim was opened.');
    assert.equal(sql('SELECT count(*) FROM evaluation_claim'), '1');
    await supplemental.getByText('Claimed. The claim is listed below.').waitFor();
    assert.equal(await supplemental.getByRole('button', { name: /^Open a claim/ }).count(), 0);

    // No rate is approved for today and the evaluator is not enrolled: each hold says who acts.
    const claim = page.locator('[data-claim]');
    await claim.getByText('No amount until a rate is approved.').waitFor();
    await claim.getByText('No evaluation rate is approved for the day of service. Who acts: a supervisor.').waitFor();
    await claim.getByText('An evaluator is not enrolled to render services on the day of service. Who acts: an administrator.').waitFor();
    await biller.accessible('evaluation claim with holds');
    await biller.screenshot('biller-evaluation-claims');
  });

  await run.check('service visits: a draft is not filed, and resuming makes no missed visit up (EI-09, EI-11)', async () => {
    const { page } = coordinator, review = supervisor.page;
    const caseId = sql(`SELECT id FROM "case" WHERE ei_number='SYN-EI-100'`), root = `/cases/${caseId}`;
    const day = offset => new Date(Date.now() + offset * 86400000).toLocaleDateString('en-CA');
    const speech = sql(`SELECT id FROM service WHERE case_id='${caseId}' AND discipline='speech' ORDER BY plan_version DESC LIMIT 1`);
    const hasVisit = sql(`SELECT first_visit_on IS NOT NULL FROM service WHERE id='${speech}'`) === 't';
    await coordinator.go(`${root}/coordinator`);
    await page.getByRole('link', { name: 'Service starts and visits', exact: true }).click();
    const panel = page.locator(`[data-visit-service="${speech}"]`);
    await panel.waitFor();
    await coordinator.accessible('service starts and visits');

    // The draft is recorded; it does not count as filed.
    await panel.getByRole('button', { name: /^Record the draft:/ }).click();
    await panel.getByLabel('Drafted on').fill(day(0));
    await coordinator.button('Record the draft').click();
    await coordinator.sees('The draft was recorded. It is not filed.');
    await panel.getByText('Draft only, not filed.').waitFor();
    assert.equal(await panel.getByRole('button', { name: /^Record the filing:/ }).count(), hasVisit ? 1 : 0);

    // Two missed visits, the first saved through a lost answer; then the parent reports that the service resumed.
    const miss = async (offset, lost) => {
      await panel.getByRole('button', { name: /^Record a missed visit:/ }).click();
      await panel.getByLabel('Missed on').fill(day(offset));
      await panel.getByLabel('Why it did not happen').fill('No teacher during the gap');
      if (lost) {
        await coordinator.accessible('missed visit form');
        await page.route(`**/api/workspace/cases/${caseId}/service-visits/missed`, async route => {
          await route.fetch();
          await route.abort('connectionreset');
        }, { times: 1 });
        await coordinator.expecting(/ERR_CONNECTION_RESET/, () => coordinator.button('Record the missed visit').click());
        await coordinator.alert('The outcome is uncertain.');
      }
      await coordinator.button('Record the missed visit').click();
      await coordinator.sees('The missed visit was recorded.');
    };
    await miss(-3, true);
    await miss(-2, false);
    assert.equal(sql(`SELECT count(*) FROM service_visit_missed WHERE service_id='${speech}'`), '2');
    await panel.getByRole('button', { name: /^Record that it resumed:/ }).click();
    await panel.getByLabel('Resumed on').fill(day(0));
    await panel.getByLabel('Who reported it').fill('Parent, by phone');
    await panel.getByLabel('What they said').fill('The ride and the teacher are back');
    await coordinator.button('Record that it resumed').click();
    await coordinator.sees('The resumption was recorded. Missed visits stay missed until each is made up.');
    await panel.getByText('2 missed, 0 made up.', { exact: false }).waitFor();

    await coordinator.go('/queue');
    await page.getByRole('link', { name: /Arrange the make-up visits/ }).click();
    await panel.getByRole('button', { name: `Record the make-up visit: speech therapy, ${day(-3)}` }).click();
    await panel.getByLabel('Make-up visit held on').fill(day(0));
    await panel.getByLabel('Attendance record that shows it').fill('Attendance sheet 12');
    await coordinator.button('Record the make-up visit').click();
    await coordinator.sees('The make-up visit was recorded.');
    await panel.getByText('2 missed, 1 made up. 1 still to make up.').waitFor();
    await coordinator.accessible('make-up visit recorded');
    await coordinator.screenshot('coordinator-service-visits');

    // A delivered visit from the provider's signed session note, and a parent's report that is never billed.
    await fileVerified(root, 'session_note', 'Synthetic speech session note');
    await coordinator.go(`${root}/service-visits`);
    await panel.getByRole('button', { name: /^Record a delivered visit:/ }).click();
    await panel.getByLabel('Recorded from').selectOption('session_note');
    await panel.getByLabel('Day of the visit').fill(day(-1));
    await panel.getByLabel('Provider', { exact: true }).selectOption({ label: 'Synthetic Speech Therapist, SLP-0001' });
    await panel.getByLabel('Started at').fill('10:00');
    await panel.getByLabel('Minutes, as the note says').fill('30');
    await panel.getByLabel('Delivered', { exact: true }).selectOption('home');
    await panel.getByLabel('Session note, filed under Documents').selectOption(sql(`SELECT id FROM case_document_upload WHERE case_id='${caseId}' AND label='Synthetic speech session note'`));
    await coordinator.accessible('delivered visit form');
    await page.route(`**/api/workspace/cases/${caseId}/service-visits/delivered`, async route => {
      await route.fetch();
      await route.abort('connectionreset');
    }, { times: 1 });
    await coordinator.expecting(/ERR_CONNECTION_RESET/, () => coordinator.button('Record the visit').click());
    await coordinator.alert('The outcome is uncertain.');
    await coordinator.button('Record the visit').click();
    await coordinator.sees('The visit was recorded.');
    assert.equal(sql(`SELECT count(*) FROM service_visit_delivery WHERE service_id='${speech}'`), '1');
    await panel.getByText('Session note: verified.', { exact: false }).waitFor();
    await panel.getByRole('button', { name: /^Record a delivered visit:/ }).click();
    await panel.getByLabel('Recorded from').selectOption('parent');
    await panel.getByLabel('Day of the visit').fill(day(0));
    await panel.getByLabel('Who reported it').last().fill('Parent, by phone');
    await panel.getByLabel('What they said').last().fill('The therapist came this morning');
    await coordinator.button('Record the visit').click();
    await coordinator.sees("The parent's report was recorded. It is not billed.");
    await panel.getByText("A parent's report. It is not billed.").waitFor();
    await coordinator.accessible('delivered visits');

    await supervisor.go(`${root}/service-visits`);
    await review.locator(`[data-visit-service="${speech}"]`).getByText('Draft only, not filed.').waitFor();
    assert.equal(await review.locator('form').count(), 0);
    await supervisor.accessible('service visits of the supervisor');

    // The biller claims the visit from the session note. The parent's report cannot be claimed.
    await biller.go(`${root}/claims`);
    const claims = biller.page;
    await claims.locator('[data-visit]').getByText("A parent's report is not billable.", { exact: false }).waitFor();
    await biller.accessible('delivered visits to claim');
    const billable = claims.locator('[data-visit]').filter({ has: claims.getByRole('button', { name: /^Open a claim: speech/i }) });
    await claims.route(`**/api/workspace/cases/${caseId}/claims/visits`, async route => {
      await route.fetch();
      await route.abort('connectionreset');
    }, { times: 1 });
    await biller.expecting(/ERR_CONNECTION_RESET/, () => billable.getByRole('button', { name: /^Open a claim/ }).click());
    await biller.alert('The outcome is uncertain.');
    await billable.getByRole('button', { name: /^Open a claim/ }).click();
    await biller.sees('The claim was opened.');
    assert.equal(sql(`SELECT count(*) FROM visit_claim`), '1');
    const visitClaim = claims.locator('[data-visit-claim]');
    await visitClaim.getByText('authorized minutes, at home', { exact: false }).waitFor();
    await visitClaim.getByText('Who acts:', { exact: false }).first().waitFor();
    await biller.accessible('visit claim with holds');
    await biller.screenshot('biller-visit-claims');
  });

  await run.check('claim steps: a supervisor approves, the biller releases once and records the submission once', async () => {
    const caseId = sql(`SELECT id FROM "case" WHERE ei_number='SYN-EI-100'`), root = `/cases/${caseId}`;
    const day = offset => new Date(Date.now() + offset * 86400000).toLocaleDateString('en-CA');
    const claimId = sql(`SELECT id FROM visit_claim WHERE case_id='${caseId}'`);
    // An invented visit rate for the days of the visit, and the billing review of the case for the supervisor.
    sql(`INSERT INTO policy_rule(agency_id,id,version,jurisdiction,activity,source_doc_id,section,effective_from,effective_to,rule_json,created_by,created_at)
      VALUES('AGY-A','SYN-VISIT-RATE',1,'SYNTHETIC','direct_service_rate','SYNTHETIC-NOT-AUTHORITATIVE','Invented','${day(-3)}','${day(3)}',
        '{"currency":"USD","visits":[{"discipline":"speech","mode":"home","amountPerVisit":83.78,"caregiverLogRequired":false}]}','TEST',now());
      INSERT INTO assignment(agency_id,id,case_id,agency_user_id,role,scope,"start",approver_id,created_by,created_at)
      VALUES('AGY-A','SYN-ASGN-BILLING-REVIEW','${caseId}','DEMO-REVIEWER','supervisor','billing_review',now()-interval '1 minute',
        'DEMO-REVIEWER','TEST',now()-interval '1 minute');
      INSERT INTO "authorization" SELECT (jsonb_populate_record(z,jsonb_build_object('version',z.version+1,
        'start_date','${day(-3)}','end_date','${day(30)}','balance_units',12))).*
        FROM "authorization" z JOIN visit_claim k ON k.id='${claimId}' JOIN service_visit_delivery d ON d.id=k.visit_id
        JOIN service s ON s.id=d.service_id WHERE z.id=s.authorization_id ORDER BY z.version DESC LIMIT 1`);
    const holds = sql(`SELECT eisc_visit_claim_facts('AGY-A','${caseId}',visit_id,id)->'holds' FROM visit_claim WHERE id='${claimId}'`);
    assert.equal(holds, '[]', `The visit claim is still held: ${holds}`);

    // The supervisor approves the claim from the supervision queue.
    await supervisor.go('/queue');
    await supervisor.page.locator(`[data-queued-claim="${claimId}"]`).getByText('Approve: a supervisor').waitFor();
    await supervisor.page.locator(`[data-queued-claim="${claimId}"]`).getByRole('link', { name: `Claims of ${caseId}` }).click();
    const reviewed = supervisor.page.locator(`[data-visit-claim="${claimId}"]`);
    await reviewed.getByLabel('What you checked (optional)').fill('Compared with the verified session note');
    await supervisor.accessible('claim approval');
    await supervisor.button('Approve the claim').click();
    await supervisor.sees('The claim was approved.');
    assert.equal(await supervisor.page.getByRole('button', { name: /^Withdraw the claim/ }).count(), 0);

    // The biller releases it. The first answer is lost, and it is released once.
    await biller.go(`${root}/claims`);
    const claim = biller.page.locator(`[data-visit-claim="${claimId}"]`);
    await claim.getByText('Approved.', { exact: false }).waitFor();
    await biller.page.route(`**/api/workspace/cases/${caseId}/claims/steps`, async route => {
      await route.fetch();
      await route.abort('connectionreset');
    }, { times: 1 });
    await biller.expecting(/ERR_CONNECTION_RESET/, () => biller.button('Release the claim', claim).click());
    await biller.alert('The outcome is uncertain.');
    await biller.button('Release the claim', claim).click();
    await biller.sees('The claim was released.');
    assert.equal(sql(`SELECT count(*) FROM claim_step WHERE claim_id='${claimId}' AND step='release'`), '1');
    assert.equal(await claim.getByRole('button', { name: /^Withdraw the claim/ }).count(), 0);

    // The submission made outside EISC, with the payer's claim reference.
    await claim.getByRole('button', { name: 'Record the submission' }).click();
    await claim.getByLabel('Claim reference from the payer').fill('SYN-CLM-100');
    await biller.accessible('claim submission form');
    await claim.locator('form').getByRole('button', { name: 'Record the submission' }).click();
    await biller.sees('The submission was recorded.');
    await claim.getByText('claim reference SYN-CLM-100', { exact: false }).waitFor();
    await biller.go('/queue');
    await biller.page.locator(`[data-queued-claim="${claimId}"]`).getByText('Submitted').waitFor();
    await biller.accessible('claims in the billing queue');
    await biller.screenshot('biller-claim-steps');
  });

  await run.check('claim payments: the payer pays, the remittance is saved once, confirmed by a supervisor and matched to a deposit', async () => {
    const { page } = biller;
    const caseId = sql(`SELECT id FROM "case" WHERE ei_number='SYN-EI-100'`), root = `/cases/${caseId}`;
    const claimId = sql(`SELECT id FROM visit_claim WHERE case_id='${caseId}'`);
    const amount = Number(sql(`SELECT amount FROM claim_step WHERE claim_id='${claimId}' AND step='approval' ORDER BY created_at DESC LIMIT 1`));
    await biller.go(`${root}/claims`);
    const claim = page.locator(`[data-visit-claim="${claimId}"]`);

    // The payer's decision, as received.
    await claim.getByRole('button', { name: "Record the payer's decision" }).click();
    await claim.getByLabel("The payer's decision").selectOption('paid');
    await claim.getByLabel("Payer's reference").fill('SYN-PAYER-100');
    await biller.accessible('payer decision form');
    await claim.getByRole('button', { name: 'Record the decision' }).click();
    await biller.sees("The payer's decision was recorded.");
    await claim.getByText('Paid on', { exact: false }).first().waitFor();

    // The remittance. The first answer is lost, and it is saved once.
    await claim.getByRole('button', { name: 'Record a remittance' }).click();
    await claim.getByLabel('Amount paid').fill(amount.toFixed(2));
    await claim.getByLabel('Remittance reference').fill('SYN-RA-100');
    await page.route(`**/api/workspace/cases/${caseId}/claims/payments`, async route => {
      await route.fetch();
      await route.abort('connectionreset');
    }, { times: 1 });
    await biller.expecting(/ERR_CONNECTION_RESET/, () => claim.getByRole('button', { name: 'Record the remittance' }).click());
    await biller.alert('The outcome is uncertain.');
    await claim.getByRole('button', { name: 'Record the remittance' }).click();
    await biller.sees('The remittance was recorded.');
    assert.equal(sql(`SELECT count(*) FROM claim_remittance WHERE claim_id='${claimId}'`), '1');
    await claim.getByText('Remittance to confirm.', { exact: false }).waitFor();

    // A supervisor who did not post it confirms it against the remittance advice.
    await supervisor.go(`${root}/claims`);
    const reviewed = supervisor.page.locator(`[data-visit-claim="${claimId}"]`);
    await reviewed.getByRole('button', { name: 'Confirm the remittance SYN-RA-100' }).click();
    await reviewed.getByLabel('Remittance advice you checked').fill('SYN-ADVICE-100');
    await supervisor.accessible('remittance confirmation');
    await reviewed.locator('form').getByRole('button', { name: 'Confirm the remittance' }).click();
    await supervisor.sees('The remittance was confirmed.');
    await reviewed.getByText('Paid.', { exact: false }).waitFor();

    // The biller matches the confirmed remittance to its bank deposit.
    const route = sql(`SELECT route FROM eisc_billing_claim_remittances('AGY-A') WHERE claim_id='${claimId}'`);
    await biller.go('/billing/deposits');
    await biller.button('Add a deposit').click();
    await page.getByLabel('Deposited on').fill(new Date().toLocaleDateString('en-CA'));
    await page.getByLabel('Amount').fill(amount.toFixed(2));
    await page.getByLabel('Route').selectOption(route);
    await page.getByLabel('Bank reference').fill('SYN-BANK-CLAIM-1');
    await biller.button('Record the deposit').click();
    await biller.sees(`Deposit SYN-BANK-CLAIM-1 is recorded and still unmatched by $${amount.toFixed(2)}.`);
    await biller.button('Match remittances to SYN-BANK-CLAIM-1').click();
    await page.getByLabel(/SYN-RA-100, visit claim/).check();
    await biller.accessible('claim remittance match form');
    await biller.button('Match the remittances').click();
    await biller.sees('Deposit SYN-BANK-CLAIM-1 is matched.');
    assert.equal(sql(`SELECT count(*) FROM claim_deposit_match WHERE case_id='${caseId}'`), '1');
    await biller.go(`${root}/claims`);
    await claim.getByText('In deposit SYN-BANK-CLAIM-1', { exact: false }).waitFor();
    await biller.accessible('claim paid and deposited');
    await biller.screenshot('biller-claim-payments');
  });

  await run.check('inspection requests: the coordinator records a request, and a supervisor delivers it through a parent inspection export', async () => {
    const { page } = coordinator, review = supervisor.page, root = '/cases/DEMO-001';
    const day = offset => new Date(Date.now() + offset * 86400000).toLocaleDateString('en-CA');
    await coordinator.go(`${root}/coordinator`);
    await page.getByRole('link', { name: 'Inspection requests of this case' }).click();
    await coordinator.sees('No inspection request recorded.');
    await coordinator.accessible('inspection requests');

    // The request, saved once through a lost answer. It is due 10 days after it was received.
    await coordinator.button('Record an inspection request').click();
    await page.getByLabel('Request received on').fill(day(-2));
    await page.getByLabel('Asked by').fill('Parent of the child');
    await page.getByLabel('What the parent asked to see').fill('The evaluation reports');
    await coordinator.accessible('inspection request form');
    await page.route('**/api/workspace/cases/DEMO-001/inspections', async route => {
      if (route.request().method() !== 'POST') return route.continue();
      await route.fetch();
      await route.abort('connectionreset');
    }, { times: 1 });
    await coordinator.expecting(/ERR_CONNECTION_RESET/, () => coordinator.button('Record the request').click());
    await coordinator.alert('The outcome is uncertain.');
    await coordinator.button('Record the request').click();
    await coordinator.sees('The request was recorded.');
    assert.equal(sql(`SELECT count(*) FROM inspection_request WHERE case_id='DEMO-001'`), '1');
    const requestId = sql(`SELECT id FROM inspection_request WHERE case_id='DEMO-001'`);
    const request = page.locator(`[data-inspection="${requestId}"]`);
    await request.getByText(`Due by ${day(8)}, in 8 days.`).waitFor();
    assert.equal(await request.getByRole('button', { name: /^Record the delivery/ }).count(), 0);
    await coordinator.go('/inspections');
    await page.locator(`[data-inspection="${requestId}"]`).getByText('Case DEMO-001: The evaluation reports').waitFor();
    await coordinator.accessible('inspection queue');

    // The supervisor prepares a parent inspection export and records its delivery, with what was withheld.
    await supervisor.go(`${root}/exports`);
    await prepareExport(supervisor, 'Parent inspection', 'Parent of the child');
    await supervisor.go(`${root}/inspections`);
    const delivered = review.locator(`[data-inspection="${requestId}"]`);
    await delivered.getByRole('button', { name: 'Record the delivery of The evaluation reports' }).click();
    await delivered.getByLabel('Reviewer export given to the parent').selectOption({ index: 1 });
    await delivered.getByLabel('Delivered on').fill(day(0));
    await delivered.getByLabel('How it was delivered').selectOption('in_person');
    await delivered.getByLabel('What was withheld and why, if anything').fill("Another child's name in a shared note");
    await supervisor.accessible('inspection delivery form');
    await supervisor.button('Record the delivery').click();
    await supervisor.sees('The delivery was recorded. The request is closed.');
    await delivered.getByText(`Delivered on ${day(0)}.`).waitFor();
    assert.equal(await delivered.getAttribute('data-inspection-status'), 'delivered');
    await supervisor.accessible('inspection delivered');
    await supervisor.screenshot('supervisor-inspection-delivered');
  });

  await run.check('retention and holds: the case shows until when it is kept, and a supervisor places and lifts a hold', async () => {
    const { page } = coordinator, review = supervisor.page, root = '/cases/DEMO-001';
    await coordinator.go(`${root}/coordinator`);
    await page.getByRole('link', { name: 'Retention and holds' }).click();
    await page.locator('[data-retention=case_record]').getByText('6 years').waitFor();
    await coordinator.sees('No retention value is approved, so the New York minimum of six years applies.');
    assert.equal(await page.getByRole('button', { name: 'Place a legal hold' }).count(), 0);
    await coordinator.accessible('retention and holds');

    // The hold, saved once through a lost answer, then lifted with its reason.
    await supervisor.go(`${root}/records`);
    await supervisor.button('Place a legal hold').click();
    await review.getByLabel('Why the records are held').fill('Synthetic litigation notice');
    await supervisor.accessible('legal hold form');
    await review.route('**/api/workspace/cases/DEMO-001/records/holds', async route => {
      await route.fetch();
      await route.abort('connectionreset');
    }, { times: 1 });
    await supervisor.expecting(/ERR_CONNECTION_RESET/, () => supervisor.button('Place the hold').click());
    await supervisor.alert('The outcome is uncertain.');
    await supervisor.button('Place the hold').click();
    await supervisor.sees('The hold was placed.');
    assert.equal(sql(`SELECT count(*) FROM legal_hold WHERE case_id='DEMO-001'`), '1');
    await review.locator('[data-held=true]').getByText('On hold.').waitFor();
    await supervisor.button('Lift the legal hold').click();
    await review.getByLabel('Why the hold ends').fill('Synthetic matter closed');
    await supervisor.button('Lift the hold').click();
    await supervisor.sees('The hold was lifted.');
    await review.locator('[data-held=false]').waitFor();
    await supervisor.accessible('legal hold lifted');
    await supervisor.screenshot('supervisor-legal-hold');
  });

  const oldNote = (() => {
    const bytes = Buffer.from(`Synthetic note of an old case ${randomBytes(8).toString('hex')}`);
    const hash = createHash('sha256').update(bytes).digest('hex'), folder = join(work, 'signed-in-blobs', 'originals');
    return { bytes, hash, folder, path: join(folder, hash) };
  })();
  await run.check('amendment and disposal: a refused amendment keeps the hearing notice, and an administrator approves a disposal once', async () => {
    const { page } = coordinator, review = supervisor.page, root = '/cases/DEMO-001';
    const day = offset => new Date(Date.now() + offset * 86400000).toLocaleDateString('en-CA');
    await coordinator.go(`${root}/records`);
    await coordinator.button('Record an amendment request').click();
    await page.getByLabel('Amendment request received on').fill(day(-1));
    await page.getByLabel("Asked by (not the child's name)").fill('Parent of the child');
    await page.getByLabel('Record the parent names').fill('Evaluation summary');
    await page.getByLabel('Change the parent asks for').fill('Remove the motor finding');
    await coordinator.accessible('amendment request form');
    await coordinator.button('Record the amendment request').click();
    await coordinator.sees('The amendment request was recorded.');
    const requestId = sql(`SELECT id FROM amendment_request WHERE case_id='DEMO-001'`);

    await supervisor.go(`${root}/records`);
    const request = review.locator(`[data-amendment="${requestId}"]`);
    await request.getByRole('button', { name: 'Decide on the amendment of Evaluation summary' }).click();
    await request.getByLabel('Decision').selectOption('refused');
    await request.getByLabel('Decided on').fill(day(0));
    await request.getByLabel('Reason').fill('The finding matches the signed report');
    await request.getByLabel('Parent told of the right to a hearing on').fill(day(0));
    await supervisor.accessible('amendment decision form');
    await supervisor.button('Record the decision').click();
    await supervisor.sees('The decision was recorded.');
    await request.getByText(`parent was told of the right to a hearing on ${day(0)}`, { exact: false }).waitFor();
    assert.equal(await request.getAttribute('data-amendment-status'), 'refused');
    await supervisor.accessible('amendment refused');

    // A closed case referred 20 years ago, with no service and one document, may be disposed of. The first answer is lost.
    mkdirSync(oldNote.folder, { recursive: true });
    writeFileSync(oldNote.path, oldNote.bytes);
    sql(`INSERT INTO person(agency_id,id,kind,verified_identity,display_name,birth_date,created_by,created_at)
      VALUES ('AGY-A','SYN-OLD-CHILD','child',true,'Synthetic Elder','2006-02-03','TEST',now());
      INSERT INTO "case" SELECT (jsonb_populate_record(c,jsonb_build_object('id','SYN-OLD','child_id','SYN-OLD-CHILD','ei_number','SYN-EI-OLD',
        'referral_date',(current_date-7305)::text,'status','closed'))).* FROM "case" c WHERE c.id='DEMO-001';
      INSERT INTO assignment(agency_id,id,case_id,agency_user_id,role,scope,"start",approver_id,created_by,created_at)
      VALUES ('AGY-A','SYN-OLD-AUDIT','SYN-OLD','DEMO-REVIEWER','supervisor','audit_export',now()-interval '1 day','DEMO-REVIEWER',
        'TEST',now()-interval '1 day');
      INSERT INTO blob(agency_id,id,bucket,hash,length_bytes,content_type,created_by,created_at)
      VALUES ('AGY-A','SYN-OLD-NOTE','originals','${oldNote.hash}',${oldNote.bytes.length},'text/plain','TEST',now());
      INSERT INTO event SELECT (jsonb_populate_record(e,jsonb_build_object('id','SYN-OLD-CALL','case_id','SYN-OLD',
        'source_blob_id','SYN-OLD-NOTE','prev_event_id',null))).* FROM event e
        WHERE e.id=(SELECT min(id) FROM event WHERE case_id='DEMO-001' AND source_blob_id IS NOT NULL)`);
    await admin.go('/admin/disposals');
    const closed = admin.page.locator('[data-disposal-case=SYN-OLD]');
    await closed.getByRole('button', { name: 'Approve the disposal of case SYN-OLD' }).click();
    await closed.getByLabel('Why it may be disposed of').selectOption('retention_reached');
    await closed.getByLabel('What you checked').fill('Synthetic retention review');
    await admin.accessible('disposal approval form');
    await admin.page.route('**/api/admin/disposals', async route => {
      if (route.request().method() !== 'POST') return route.continue();
      await route.fetch();
      await route.abort('connectionreset');
    }, { times: 1 });
    await admin.expecting(/ERR_CONNECTION_RESET/, () => admin.button('Approve the disposal').click());
    await admin.alert('The outcome is uncertain.');
    await admin.button('Approve the disposal').click();
    await admin.sees('The disposal of case SYN-OLD was approved. A second person carries it out.');
    assert.equal(sql(`SELECT count(*) FROM disposal_approval WHERE case_id='SYN-OLD'`), '1');
    assert.equal(await closed.getAttribute('data-disposal'), 'approved');
    await admin.accessible('disposal approved');
    await admin.screenshot('admin-disposal-approved');
  });

  await run.check('disposal: a second person carries it out once, and the document and the records of the case are gone', async () => {
    const { page } = supervisor;
    await supervisor.go('/cases/SYN-OLD/records');
    await supervisor.button('Carry out the disposal').click();
    await page.getByLabel('What you checked before carrying it out').fill('Synthetic retention and hold check');
    await supervisor.accessible('disposal carry-out form');
    await page.route('**/api/workspace/cases/SYN-OLD/records/disposal', async route => {
      await route.fetch();
      await route.abort('connectionreset');
    }, { times: 1 });
    await supervisor.expecting(/ERR_CONNECTION_RESET/, () => supervisor.button('Dispose of the records').click());
    await supervisor.alert('The outcome is uncertain.');
    await supervisor.button('Dispose of the records').click();
    await supervisor.sees('The disposal was carried out.');
    await supervisor.sees('Records of a disposed case');
    assert.equal(sql(`SELECT count(*) FROM disposal_record WHERE case_id='SYN-OLD'`), '1');
    assert.equal(sql(`SELECT count(*) FROM event WHERE case_id='SYN-OLD'`), '0');
    assert.equal(sql(`SELECT count(*) FROM person WHERE id='SYN-OLD-CHILD' AND display_name IS NULL`), '1');
    assert.equal(existsSync(oldNote.path), false, 'The document file of the disposed case is still there.');
    await supervisor.accessible('disposal carried out');
    await supervisor.screenshot('supervisor-disposal-carried-out');
  });

  await run.check('exposure: access stops at once, the viewers are listed, and the report, receipt and closing are kept', async () => {
    const { page } = supervisor;
    const day = offset => new Date(Date.now() + offset * 86400000).toLocaleDateString('en-CA');
    sql(`INSERT INTO person(agency_id,id,kind,verified_identity,display_name,birth_date,created_by,created_at)
      VALUES ('AGY-A','SYN-LEAK-CHILD','child',true,'Synthetic Leak','2025-02-03','TEST',now());
      INSERT INTO "case" SELECT (jsonb_populate_record(c,jsonb_build_object('id','SYN-LEAK','child_id','SYN-LEAK-CHILD',
        'ei_number','SYN-EI-LEAK'))).* FROM "case" c WHERE c.id='DEMO-001';
      INSERT INTO assignment(agency_id,id,case_id,agency_user_id,role,scope,"start",approver_id,created_by,created_at)
      VALUES ('AGY-A','SYN-LEAK-AUDIT','SYN-LEAK','DEMO-REVIEWER','supervisor','audit_export',now()-interval '1 day','DEMO-REVIEWER',
        'TEST',now()-interval '1 day'),
        ('AGY-A','SYN-LEAK-BILLING','SYN-LEAK','DEMO-BILLER','biller','billing',now()-interval '1 day','DEMO-REVIEWER',
        'TEST',now()-interval '1 day')`);
    await supervisor.go('/exposures');
    await supervisor.sees('No exposure is recorded.');
    await page.getByLabel('Case', { exact: true }).fill('SYN-LEAK');
    await page.getByLabel('Accounts whose access stops, separated by commas').fill('DEMO-BILLER');
    await page.getByLabel('Discovered on').fill(day(-1));
    await page.getByLabel('What happened').fill('A synthetic billing screen was left open in a shared room');
    await supervisor.accessible('exposure form');
    await page.route('**/api/workspace/exposures', async route => {
      if (route.request().method() !== 'POST') { await route.continue(); return; }
      await route.fetch();
      await route.abort('connectionreset');
    }, { times: 1 });
    await supervisor.expecting(/ERR_CONNECTION_RESET/, () => supervisor.button('Open the exposure').click());
    await supervisor.alert('The outcome is uncertain.');
    await supervisor.button('Open the exposure').click();
    await supervisor.sees('The exposure of case SYN-LEAK was opened.');
    assert.equal(sql(`SELECT count(*) FROM exposure WHERE case_id='SYN-LEAK'`), '1');
    assert.equal(sql(`SELECT count(*) FROM assignment WHERE id='SYN-LEAK-BILLING' AND "end"<=now()`), '1');
    await page.getByRole('link', { name: 'Open the exposure' }).click();
    await supervisor.sees('Who acted on the records');
    await supervisor.accessible('exposure');

    await page.getByLabel('What was sent').selectOption('report');
    await page.getByLabel('Sent to').fill('Synthetic bureau of early intervention');
    await page.getByLabel('How', { exact: true }).selectOption('portal');
    await page.getByLabel('Sent on').fill(day(0));
    await page.getByLabel('What it said').fill('What was seen, by whom, and that access stopped');
    await supervisor.button('Record it').click();
    await supervisor.sees('The report was recorded.');
    await page.getByLabel('Receipt from Synthetic bureau of early intervention on').fill(day(0));
    await page.getByLabel('Evidence of receipt').fill('Portal confirmation SYN-0001');
    await supervisor.button('Record the receipt').click();
    await supervisor.sees('The receipt from Synthetic bureau of early intervention was recorded.');
    await page.getByLabel('Closed on').fill(day(0));
    await page.getByLabel('Why it can be closed').fill('Access stopped and the report was received');
    await supervisor.button('Close the exposure').click();
    await supervisor.sees('The exposure was closed.');
    assert.equal(sql(`SELECT count(*) FROM exposure_receipt WHERE case_id='SYN-LEAK'`), '1');
    assert.equal(sql(`SELECT count(*) FROM exposure_closure WHERE case_id='SYN-LEAK'`), '1');
    await supervisor.accessible('exposure closed');
    await supervisor.screenshot('supervisor-exposure-closed');
  });

  await run.check('transition: the notice starts 30 days, and a written objection blocks only the notification (T07)', async () => {
    const { page } = coordinator, review = supervisor.page;
    const caseId = sql(`SELECT id FROM "case" WHERE ei_number='SYN-EI-100'`), root = `/cases/${caseId}`;
    const day = offset => new Date(Date.now() + offset * 86400000).toLocaleDateString('en-CA');
    // An administrator gives the coordinator the transition assignment for this case.
    sql(`INSERT INTO assignment(agency_id,id,case_id,agency_user_id,role,scope,"start",approver_id,created_by,created_at)
      SELECT agency_id,'SYN-ASGN-TRANSITION',id,assigned_coordinator_id,'coordinator','transition',now()-interval '1 minute',
        assigned_coordinator_id,'TEST',now()-interval '1 minute' FROM "case" WHERE id='${caseId}'`);
    await coordinator.go(`${root}/coordinator`);
    await page.getByRole('link', { name: 'Transition to preschool', exact: true }).click();
    await page.getByText('No notice on file.').waitFor();
    await coordinator.accessible('transition to preschool');

    // The notice, saved once through a lost answer. The district can be told only after 30 full days.
    await coordinator.button('Record the notice to the parent').click();
    await page.getByLabel('Given to the parent on').fill(day(-10));
    await page.getByLabel('How it was given').selectOption('in_person');
    await coordinator.accessible('notice form');
    await page.route(`**/api/workspace/cases/${caseId}/transition/notices`, async route => {
      await route.fetch();
      await route.abort('connectionreset');
    }, { times: 1 });
    await coordinator.expecting(/ERR_CONNECTION_RESET/, () => coordinator.button('Record the notice').click());
    await coordinator.alert('The outcome is uncertain.');
    await coordinator.button('Record the notice').click();
    await coordinator.sees('The notice was recorded. The 30 days count from the day after it.');
    await page.getByText(`The district can be notified from ${day(21)}`, { exact: false }).waitFor();
    assert.equal(sql(`SELECT count(*) FROM transition_notice WHERE case_id='${caseId}'`), '1');
    await coordinator.go(`${root}/closing`);
    await coordinator.sees('The family has 30 full days after the notice to object in writing.');

    // The family objects in writing. Only the notification stops.
    await coordinator.go(`${root}/transition`);
    await coordinator.button('Record a written objection').click();
    await page.getByLabel('Written objection received on').fill(day(0));
    await page.getByLabel('Signed by').fill('Parent');
    await page.getByLabel('What it says').fill('We do not want the district told yet');
    await coordinator.button('Record the objection').click();
    await coordinator.sees('The objection was recorded. The district will not be notified.');
    await page.getByText('The family objected in writing.').waitFor();
    await coordinator.accessible('objection recorded');
    await coordinator.screenshot('coordinator-transition');
    await coordinator.go(`${root}/closing`);
    await coordinator.sees('The family objected in writing, so the district must not be notified.');

    await supervisor.go(`${root}/transition`);
    await review.getByText('Written objection received on', { exact: false }).waitFor();
    assert.equal(await review.getByRole('button', { name: 'Record a written objection' }).count(), 0);
    await supervisor.accessible('transition read by the supervisor');
  });

  await run.check('transition: a declined referral and finished assessments decide nothing (EI-17, EI-18)', async () => {
    const { page } = coordinator, review = supervisor.page;
    const caseId = sql(`SELECT id FROM "case" WHERE ei_number='SYN-EI-100'`), root = `/cases/${caseId}`;
    const day = offset => new Date(Date.now() + offset * 86400000).toLocaleDateString('en-CA');
    await coordinator.go(`${root}/transition`);
    const record = async (kind, fill) => {
      await coordinator.button('Record a transition step').click();
      await page.getByLabel('What happened').selectOption(kind);
      await page.getByLabel('On', { exact: true }).fill(day(0));
      await fill();
      await coordinator.accessible(`transition step ${kind}`);
      await coordinator.button('Record the step').click();
      await coordinator.sees('The step was recorded.');
    };
    await record('referral_declined', async () => {
      await page.getByLabel('Who said so, or which paper').fill('Parent, by phone');
      await page.getByLabel('What it says').fill('No preschool evaluation now; keep the visits');
    });
    await page.getByText('The parent declined the preschool referral. EI services go on.').waitFor();
    await record('evaluation_update', async () => {
      await page.getByLabel('Assessments reported finished').selectOption('yes');
      await page.getByLabel('Still missing, if anything').fill('Health form');
      await page.getByLabel('The parent took part').selectOption('no');
      await page.getByLabel('Who said so, or which paper').fill('Preschool evaluation coordinator');
      await page.getByLabel('What it says').fill('The agency follows up on the form itself');
    });
    await page.getByText('Still missing: Health form.', { exact: false }).waitFor();
    await page.getByText('No committee decision recorded.').waitFor();
    assert.equal(sql(`SELECT count(*) FROM transition_step WHERE case_id='${caseId}'`), '2');
    await coordinator.screenshot('coordinator-transition-steps');

    await supervisor.go(`${root}/transition`);
    await review.getByText('Still missing: Health form.', { exact: false }).waitFor();
    assert.equal(await review.getByRole('button', { name: 'Record a transition step' }).count(), 0);
  });

  await run.check('transition: only a receipt delivers a document, and reports need their own permission (EI-16)', async () => {
    const { page } = coordinator;
    const caseId = sql(`SELECT id FROM "case" WHERE ei_number='SYN-EI-100'`), root = `/cases/${caseId}`;
    const day = new Date().toLocaleDateString('en-CA');
    await coordinator.go(`${root}/transition`);
    await coordinator.button('Record a permission').click();
    await page.getByLabel('The parent allowed sending').selectOption('forms');
    await page.getByLabel('Signed on').fill(day);
    await page.getByLabel('Signed by').fill('Parent');
    await coordinator.accessible('transfer permission');
    await coordinator.button('Record the permission').click();
    await coordinator.sees('The permission was recorded.');

    await coordinator.button('Record a transfer').click();
    await page.getByLabel('Sent on').fill(day);
    await page.getByLabel('How it was sent').fill('District transfer system');
    await page.getByLabel('Forms sent, one per line').fill('IFSP\nTransition plan');
    await page.getByLabel('Evaluation reports sent, one per line').fill('Evaluation report');
    await coordinator.accessible('transfer');
    await coordinator.expecting(refused(409, '/transition/transfers'), () => coordinator.button('Record the transfer').click());
    await coordinator.sees('Record the parent’s separate permission to send the evaluation reports first');
    await page.getByLabel('Evaluation reports sent, one per line').fill('');
    await coordinator.button('Record the transfer').click();
    await coordinator.sees('The transfer was recorded.');

    await coordinator.button(`Record a receipt for the transfer of ${day}`).click();
    await page.getByLabel('Received on').fill(day);
    await page.getByLabel('Receipt reference').fill('RCPT-1');
    await page.getByLabel('IFSP').check();
    await coordinator.accessible('transfer receipt');
    await coordinator.button('Record the receipt').click();
    await coordinator.sees('The receipt was recorded.');
    await page.getByText('Receipt RCPT-1 on', { exact: false }).waitFor();
    await page.getByText('no receipt yet').first().waitFor();
    assert.equal(sql(`SELECT count(*) FROM transition_receipt WHERE case_id='${caseId}'`), '1');
    await coordinator.screenshot('coordinator-transition-transfer');
  });

  await run.check('closing: signing and sending the form set no exit; the official exit comes from the state record (EI-19)', async () => {
    const { page } = coordinator;
    const caseId = sql(`SELECT id FROM "case" WHERE ei_number='SYN-EI-100'`), root = `/cases/${caseId}`;
    const day = offset => new Date(Date.now() + offset * 86400000).toLocaleDateString('en-CA');
    await coordinator.go(`${root}/closing`);
    await coordinator.sees('Record the closing reason below.');
    const record = async (kind, fill, expectRefusal = false) => {
      await coordinator.button('Record a closing fact').click();
      await page.getByLabel('What happened').selectOption(kind);
      await fill();
      await coordinator.accessible(`closing fact ${kind}`);
      if (expectRefusal) await coordinator.expecting(refused(409, '/transition/closing'), () => coordinator.button('Record the closing fact').click());
      else {
        await coordinator.button('Record the closing fact').click();
        await page.locator(`[data-closing-fact="${kind}"]`).first().waitFor();
      }
    };
    await record('reason', async () => {
      await page.getByLabel('On', { exact: true }).fill(day(-2));
      await page.getByLabel('Reason', { exact: true }).selectOption('withdrawal');
      await page.getByLabel('Exit requested for').fill(day(-2));
      await page.getByLabel('Who gave the reason').fill('Parent, by phone');
    });
    await coordinator.sees('The family withdrew, so record the signed closure form below.');
    await record('form_sent', async () => {
      await page.getByLabel('On', { exact: true }).fill(day(-1));
      await page.getByLabel('How it was sent').fill('Fax to the state');
      await page.getByLabel('Transmission reference').fill('FAX-1');
    }, true);
    await coordinator.sees('Record the signed closure form first, on or before this day.');
    await page.getByLabel('On', { exact: true }).fill(day(-2));
    await page.getByLabel('What happened').selectOption('form_signed');
    await page.getByLabel('Signed by').fill('Parent');
    await coordinator.button('Record the closing fact').click();
    await page.locator('[data-closing-fact="form_signed"]').waitFor();
    await record('form_sent', async () => {
      await page.getByLabel('On', { exact: true }).fill(day(-1));
      await page.getByLabel('How it was sent').fill('Fax to the state');
      await page.getByLabel('Transmission reference').fill('FAX-1');
    });
    await page.getByText('No official exit recorded.', { exact: false }).waitFor();
    await coordinator.sees('Record the official exit from the state record below.');
    await record('official_exit', async () => {
      await page.getByLabel('On', { exact: true }).fill(day(0));
      await page.getByLabel('Where the exit is shown').fill('State record');
      await page.getByLabel('State record reference').fill('STATE-EXIT-1');
    });
    await page.getByText(`Official exit on ${day(0)}, state record STATE-EXIT-1.`).waitFor();
    assert.equal(sql(`SELECT count(*) FROM case_closing_fact WHERE case_id='${caseId}'`), '4');
    await coordinator.screenshot('coordinator-closing-facts');
  });

  await run.check('emergency access: issue, read and revoke', async () => {
    const { page } = admin;
    await admin.go('/admin/emergency');
    await page.getByLabel('Case reference').fill('DEMO-001');
    await page.getByLabel('Recipient account ID').fill('DEMO-COORD-B');
    await page.getByLabel('Justification').fill('Synthetic emergency walkthrough');
    await admin.button('Issue emergency grant').click();
    await admin.button('Revoke grant').waitFor();
    await admin.accessible('emergency grants');
    await second.page.bringToFront();
    await second.go('/emergency');
    await second.button('Open restricted summary').click();
    await second.sees('Restricted coordination summary');
    await second.accessible('emergency summary');
    await admin.button('Revoke grant').click();
    await admin.button('Confirm revocation').click();
    await admin.sees('revoked');
    await second.button('Refresh grants').click();
    await second.sees('No emergency grants found.');
  });

  await run.check('every page survives a reload, for the person who uses it', async () => {
    const pages = [
      [admin, ['/queue', '/admin/accounts', '/admin/assignments', '/admin/emergency', '/policy-values', '/billing-authority']],
      [coordinator, ['/queue', '/referrals', '/coverage', '/delegated-reports', '/cases/DEMO-001/delegated-reports', '/emergency',
        '/cases/DEMO-001/coordinator', '/cases/DEMO-001/documents', '/cases/DEMO-001/closing', '/cases/DEMO-001/family', '/cases/DEMO-001/plan', '/cases/DEMO-001/changes', '/cases/DEMO-001/follow-up', '/cases/DEMO-001/service-visits', '/cases/DEMO-001/transition', '/cases/DEMO-001/consents', '/cases/DEMO-001/ai']],
      [supervisor, ['/queue', '/referrals', '/cases/DEMO-001/supervision', '/cases/DEMO-001/billing-review', '/cases/DEMO-001/exports',
        '/cases/DEMO-001/documents', '/cases/DEMO-001/family', '/cases/DEMO-001/plan', '/cases/DEMO-001/changes', '/cases/DEMO-001/follow-up', '/cases/DEMO-001/service-visits', '/cases/DEMO-001/transition', '/cases/DEMO-001/consents', '/cases/DEMO-001/packet', '/cases/DEMO-001/findings', '/cases/DEMO-001/visits', '/cases/DEMO-001/submission', '/cases/DEMO-001/evidence', '/policy-values', '/billing-authority', '/exposures']],
      [evaluator, ['/queue', '/cases/DEMO-001/evaluation', '/cases/DEMO-001/packet', '/cases/DEMO-001/findings', '/cases/DEMO-001/visits', '/cases/DEMO-001/submission']],
      [biller, ['/queue', '/billing/lines/DEMO-LINE-001', '/cases/DEMO-001/claims']]
    ];
    await Promise.all(pages.map(async ([person, paths]) => {
      for (const path of paths) {
        await person.go(path);
        await person.button('Sign out').waitFor();
        assert.equal(new URL(person.page.url()).pathname, path);
        // The referral step approved a packet deadline, and that of the demo case has passed.
        assert.equal(await person.page.locator('.error-message', { hasNotText: 'Packet deadline overdue.' }).count(), 0, `${path} shows an error.`);
        await person.accessible(path);
      }
    }));
  });

  await run.check('restart: a stopped service is explained and the session survives', async () => {
    const { page } = coordinator;
    await coordinator.go('/queue');
    await run.api.stop();
    await Promise.all(run.people.filter(person => person !== coordinator).map(person => person.page.goto('about:blank')));
    await coordinator.expecting(unreachable, () => coordinator.button('Refresh').click());
    await coordinator.alert(/Unable to load your assigned work/);
    await coordinator.accessible('service stopped');
    await coordinator.expecting([], () => run.api.start());
    await coordinator.button('Try again').first().click();
    await page.getByRole('heading', { name: 'Your tasks' }).waitFor();
    await page.reload();
    await coordinator.settled();
    await coordinator.sees('Your tasks');
  });

  await run.check('database unavailable: explained, then recovered', async () => {
    const { page } = coordinator;
    await run.api.database.disconnect();
    await coordinator.expecting(/status of 503 .*\/api\//, () => page.reload());
    await coordinator.alert('The local database cannot be reached.');
    await coordinator.accessible('database unavailable');
    await run.api.database.connect();
    await coordinator.button('Try again').click();
    await coordinator.button('Sign out').waitFor();
    await coordinator.settled();
    await coordinator.sees('Your tasks');
  });

  await run.check('session expiry: asks for sign-in and keeps the page', async () => {
    const { page } = coordinator;
    await coordinator.go('/cases/DEMO-001/coordinator');
    sql(`SELECT set_config('eisc.agency_id','AGY-A',false);
      UPDATE browser_session SET created_at=created_at-interval '40 minutes', last_seen_at=last_seen_at-interval '31 minutes'
      WHERE actor_id='OSC-001' AND revoked_at IS NULL;`);
    await coordinator.expecting(refused(401, '/api/workspace/'), () => coordinator.button('Refresh').first().click());
    await page.getByLabel('Username').waitFor();
    await coordinator.signIn();
    assert.equal(new URL(page.url()).pathname, '/cases/DEMO-001/coordinator');
    await coordinator.sees('Outstanding commitments');
  });

  await run.check('administrator: a disabled account is signed out and refused', async () => {
    const { page } = admin;
    await evaluator.go('/queue');
    await admin.go('/admin/accounts');
    await admin.button('Disable', page.locator('tr[data-account=M16-EVAL]')).click();
    await admin.button('Confirm: disable').click();
    await admin.sees('m16-evaluator was disabled.');
    await evaluator.expecting(refused(401, '/api/workspace/'), () => evaluator.button('Refresh').click());
    await evaluator.page.getByLabel('Username').fill(evaluator.username);
    await evaluator.page.getByLabel('Password').fill(evaluator.password);
    await evaluator.expecting(refused(401, '/api/auth/password'), () => evaluator.button('Continue').click());
    await evaluator.alert('Sign-in failed.');
    await admin.sees('Administrative history');
    await admin.signOut();
  });

  await run.check('the audit chain is still intact', async () => {
    assert.match(sql("SELECT set_config('eisc.agency_id','AGY-A',false); SELECT eisc_verify_audit_chain();"), /\nt$/);
  });
}

function contacts(text) {
  return Number(sql(`SELECT count(*) FROM event WHERE confirmed_facts::text LIKE '%${text}%'`));
}

async function openTask(person, title) {
  const row = person.page.getByRole('table', { name: 'Outstanding commitments' }).locator('tr', { hasText: title });
  await row.getByRole('button').click();
  await person.page.locator('#completion-workspace').waitFor();
}

async function prepareExport(person, purpose, recipient) {
  await person.page.getByLabel('Purpose of the release').selectOption({ label: purpose });
  await person.page.getByLabel('Recipient').fill(recipient);
  await person.button('Prepare export').click();
  await person.sees('Export prepared.');
}

// Opens and downloads the newest export, and compares the file with its manifest.
async function checkExport(person) {
  const { page } = person;
  const item = page.locator('[data-export-id]').first();
  await person.button('Open', item).click();
  await person.sees('Every file matches its hash in the manifest.');
  await page.getByLabel('Section').selectOption('contact');
  await page.locator('.export-record summary').first().click();
  await page.locator('.export-record dl').first().waitFor();

  const save = async (name, done) => {
    const [file] = await Promise.all([page.waitForEvent('download'), person.button(name, item).click()]);
    await person.sees(done);
    return readFileSync(await file.path());
  };
  const data = await save('Download data file', /^Downloaded .*-records\.ndjson\.$/);
  const manifest = JSON.parse(await save('Download manifest', /^Downloaded .*-manifest\.json\.$/));
  const matches = (name, bytes) => assert.equal(createHash('sha256').update(bytes).digest('hex'),
    manifest.files.find(file => file.name === name)?.sha256, `${name} differs from its manifest.`);
  matches('records.ndjson', data);
  matches('index.pdf', await save('Download PDF', /^Downloaded .*-index\.pdf\.$/));
  assert.equal((await save('Download packet (ZIP)', /^Downloaded .*\.zip\.$/)).subarray(0, 2).toString(), 'PK');
  const records = data.toString('utf8').trimEnd().split('\n').map(line => JSON.parse(line));
  assert.equal(records.length, manifest.recordCount);
  for (const section of ['contact', 'task'])
    assert.ok(records.some(record => record.section === section), `The data file has no ${section}.`);
  await item.locator('summary', { hasText: /^Release history \((?:[5-9]|\d\d)\)$/ }).click();
  await person.sees(/^Manifest downloaded by /);
}

// Demo Mode, before a reset, after it, and after restoring the backup.
const demoText = 'Synthetic contact before the reset.';

async function demo(run, phase) {
  const person = await run.person('demo');
  const { page } = person;
  await run.check(`demo ${phase}: open the queue from the database`, async () => {
    await person.go('/queue');
    await person.sees('DEMO MODE');
    await person.sees('Your tasks');
    assert.equal(await page.title(), 'DEMO | EISC');
  });

  if (phase === 'before') await run.check('demo before: work in all four queues', async () => {
    for (const [tab, proof] of [['Evaluation work', 'Packet deadline'], ['Billing work', 'Days not calculated yet'],
      ['Supervision', 'Operational attention'], ['Coordinator work', 'Your tasks']]) {
      await person.button(tab).click();
      await person.sees(proof);
      await person.accessible(`demo ${tab}`);
    }
    await person.go('/cases/DEMO-001/coordinator');
    await person.button('Document contact').click();
    await page.getByLabel('Activity date and time').fill(localInput(-5));
    await page.getByLabel('Fact 1').fill(demoText);
    await person.button('Save confirmed contact').click();
    await person.acknowledge();
    await person.screenshot('demo-case');
    await person.go('/cases/DEMO-001/exports');
    await prepareExport(person, 'Internal review', 'Synthetic compliance lead');
  });

  await run.check(`demo ${phase}: the case shows the right history`, async () => {
    await person.go('/cases/DEMO-001/coordinator');
    await person.sees('Latest contacts');
    const shown = await page.getByRole('table', { name: 'Latest contacts' }).getByText(demoText).count();
    assert.equal(shown > 0, phase !== 'after-reset');
  });

  await run.check(`demo ${phase}: the reviewer export follows the database`, async () => {
    await person.go('/cases/DEMO-001/exports');
    await person.sees('Prepare an export');
    if (phase === 'after-reset') await person.sees('No export of this case has been prepared.');
    else await checkExport(person);
  });

  await run.check(`demo ${phase}: sign out and sign in again`, async () => {
    await person.signOut();
    await page.getByLabel('Username').fill('demo');
    await page.getByLabel('Password').fill('demo');
    await person.button('Continue').click();
    await person.button('Sign out').waitFor();
  });
}

const parts = {
  'signed-in': signedIn,
  'demo-before': run => demo(run, 'before'),
  'demo-after-reset': run => demo(run, 'after-reset'),
  'demo-after-restore': run => demo(run, 'after-restore')
};
assert.ok(parts[part], 'Unknown part.');
const isDemo = part.startsWith('demo');
const origin = `${isDemo ? 'http' : 'https'}://127.0.0.1:${port}`;

// Passwords reach the API through its environment, never its command line.
const api = new Api({
  origin,
  args: ['--Agency:Id=AGY-A', '--Features:AiEnabled=false', `--DemoMode=${isDemo}`,
    '--Api:BindAddress=127.0.0.1', `--Blobs:RootPath=${join(work, isDemo ? 'blobs' : 'signed-in-blobs')}`,
    '--BrowserAuth:Enabled=true', `--BrowserAuth:Origin=${origin}`, '--BrowserAuth:DataMode=synthetic',
    `--BrowserAuth:KeyPath=${join(work, 'browser.key')}`, `--BrowserAuth:WebRoot=${setting('EISC_INTERACTIVE_WEB_ROOT')}`,
    ...isDemo ? [] : [`--Api:ServerCertificatePath=${join(work, 'server.pfx')}`,
      `--Api:ClientBindingsPath=${join(work, 'client-bindings.json')}`]]
});

const run = new Run(part, api);
let failure;
try {
  await run.open();
  await parts[part](run);
} catch (error) { failure = error; }
const passed = await run.finish(failure);
if (passed) console.log(`M16_${part.toUpperCase().replaceAll('-', '_')}_PASS: ${run.checked.size} screens checked for accessibility`);
process.exit(passed ? 0 : 1);
