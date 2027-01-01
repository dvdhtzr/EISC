// Takes the screenshots of the guides: node stills.mjs [output folder]
import { mkdirSync } from 'node:fs';
import { join, resolve } from 'node:path';
import { localInput } from '../../../tests/interactive/harness.mjs';
import { assign, hire, openCompany } from './company.mjs';
import { prepare } from './environment.mjs';
import { acknowledge, act, openTask, panel, promise, said } from './scenes.mjs';
import { Stage } from './stage.mjs';

process.env.TZ = 'America/New_York';
const output = resolve(process.argv[2] ?? join(import.meta.dirname, '../source/images'));
mkdirSync(output, { recursive: true });
const environment = await prepare(output);
const s = new Stage({ output, durations: {}, record: false });
let company;

// A picture of the whole window, or of the area that the given parts cover.
async function still(guest, name, parts, { space = 8 } = {}) {
  const { page } = guest;
  await page.mouse.move(0, 0);
  await page.evaluate(() => document.activeElement?.blur());
  const path = join(output, `${name}.jpg`), look = { path, type: 'jpeg', quality: 88 };
  if (!parts) { await page.evaluate(() => window.scrollTo(0, 0)); await page.screenshot(look); return; }
  await page.evaluate(() => window.scrollTo(0, 0));
  const boxes = await Promise.all([parts].flat().map(part => part.boundingBox()));
  const left = Math.min(...boxes.map(b => b.x)) - space, top = Math.min(...boxes.map(b => b.y)) - space;
  const clip = { x: Math.max(0, left), y: Math.max(0, top), width: Math.max(...boxes.map(b => b.x + b.width)) + space - left, height: Math.max(...boxes.map(b => b.y + b.height)) + space - top };
  await page.screenshot({ ...look, fullPage: true, clip });
}

try {
  company = await openCompany({ view: { width: 1180, height: 760 }, scale: 2 });
  const { admin } = company;
  await admin.go('/queue');
  await still(admin, 'sign-in', admin.page.locator('.login-card'), { space: 0 });
  const { coordinator, supervisor, evaluator, biller, second } = await hire(company);
  await assign(company);
  const c = coordinator.page;
  await still(admin, 'case-assignments', admin.page.locator('[data-access-scope=evaluation]'));

  await coordinator.go('/queue');
  await still(coordinator, 'coordinator-queue');
  await c.getByRole('link', { name: /^Open case DEMO-001/ }).first().click();
  await c.getByRole('heading', { name: 'Outstanding commitments' }).waitFor();
  await coordinator.settled();
  await still(coordinator, 'service-status', panel(coordinator, 'Service status'));
  await still(coordinator, 'monthly', panel(coordinator, 'Monthly conversation'));
  await coordinator.button('Document contact').click();
  await c.getByLabel('Activity date and time').fill(localInput(-20));
  await c.getByLabel('Fact 1').fill(said);
  await c.getByLabel('Reported by').selectOption('parent');
  await c.getByLabel('Actual participant (if known)').selectOption('PRN-001');
  await c.getByLabel('What have you agreed to do?').fill(promise);
  await c.locator('#commitment-due').fill(localInput(24 * 60));
  await still(coordinator, 'contact-facts', c.locator('fieldset').filter({ has: c.getByLabel('Fact 1') }));
  await still(coordinator, 'contact-next', c.locator('fieldset').filter({ has: c.locator('#commitment-due') }));
  await coordinator.button('Save confirmed contact').click();
  await coordinator.button('Acknowledge and return to workspace').waitFor();
  await still(coordinator, 'saved', c.locator('#main-content > *').first());
  await acknowledge(s, coordinator);
  await c.getByRole('heading', { name: 'Outstanding commitments' }).waitFor();
  await still(coordinator, 'commitments', panel(coordinator, 'Outstanding commitments'));
  await openTask(s, coordinator, 'Confirm first visit');
  await c.locator('#closing-evidence').selectOption({ index: 1 });
  await still(coordinator, 'first-visit', c.locator('.task-completion'));

  await coordinator.go('/cases/DEMO-001/coordinator');
  await coordinator.button('Open staffing work for SVC-DEMO-OT').click();
  const service = c.locator('#service-SVC-DEMO-OT');
  await coordinator.button('Record timing evidence', service).click();
  await service.getByLabel('Reported parent signature date').fill('2026-10-12');
  await service.getByLabel('Reported written consent date').fill('2026-10-12');
  await service.getByLabel('Reported projected initiation date').fill('2026-10-26');
  await service.getByLabel('Device applicability').selectOption('ordinary');
  await service.getByLabel('Reported source reference').fill('Signed plan, page 4');
  await still(coordinator, 'timing', service.locator('form').filter({ has: c.getByLabel('Reported parent signature date') }));
  // The plan, the family's answers and the concern are entered on other pages, so this picture gets them ready.
  await c.route('**/api/workspace/cases/DEMO-001/coordinator', async route => {
    const response = await route.fetch(), data = await response.json();
    const by = status => ({ status, by: status === 'verified' ? 'DEMO-REVIEWER' : 'OSC-001', at: '2026-10-28T14:05:00Z' });
    const answer = { serviceId: 'SVC-SPCH-001', discipline: 'speech', recipients: null, fields: null, channel: null };
    Object.assign(data.facts, {
      access: { plans: true, staffing: true, consents: true },
      plan: { signedOn: '2026-10-12', effectiveFrom: '2026-10-12', effectiveTo: null, waiting: false, proof: by('verified') },
      starts: data.facts.starts.filter(item => item.discipline !== 'occupational_therapy'),
      concern: { text: 'Can the visits be in the afternoon?', openedOn: '2026-10-26', isOpen: true, otherOpen: 0, proof: by('reported') },
      consents: [{ ...answer, purpose: 'telehealth', answer: 'refused', answeredOn: '2026-10-26', proof: by('reported') },
        { ...answer, purpose: 'service_start', answer: 'given', answeredOn: '2026-10-12', recipients: ['Synthetic Speech Agency'],
          fields: ['service_needs'], channel: 'written', proof: by('verified') }]
    });
    await route.fulfill({ response, json: data });
  }, { times: 1 });
  await coordinator.go('/cases/DEMO-001/coordinator');
  await c.getByText('Can the visits be in the afternoon?').waitFor();
  await still(coordinator, 'call-facts', panel(coordinator, 'Before you call'));
  await coordinator.go('/cases/DEMO-001/closing');
  await still(coordinator, 'closing', [panel(coordinator, '1. Transition plan'), panel(coordinator, '3. Close the case')]);
  await coordinator.go('/cases/DEMO-001/ai');
  await still(coordinator, 'ai-off', c.getByRole('heading', { name: 'AI is OFF' }).locator('xpath=..'));

  // A correction: the earlier version stays in the history.
  await coordinator.go('/cases/DEMO-001/coordinator');
  const text = 'Agency offered one weekly visit. The plan needs two.';
  await coordinator.button('Document contact').click();
  await c.getByLabel('Activity type').selectOption({ label: 'Staffing phone call' });
  await c.getByLabel('Activity date and time').fill(localInput(-40));
  await c.getByLabel('Start time (if known)').fill(localInput(-40));
  await c.getByLabel('End time (if known)').fill(localInput(-31));
  await c.getByLabel('Fact 1').fill(text);
  await coordinator.button('Save confirmed contact').click();
  await acknowledge(s, coordinator);
  const history = panel(coordinator, 'Case history');
  await history.locator('tr', { hasText: text }).first().getByRole('button', { name: 'Correct PAPONE note' }).click();
  await c.getByLabel('Correct the start or end time').check();
  await c.getByLabel('Corrected end time').fill(`${localInput(-32)}:00`);
  await c.getByLabel('Reason for the time correction').fill('Call ended one minute earlier');
  await still(coordinator, 'correction', c.locator('fieldset').filter({ has: c.getByLabel('Corrected end time') }));
  await coordinator.button('Save linked correction').click();
  await acknowledge(s, coordinator);
  await still(coordinator, 'history', c.locator('table[aria-label="Case history"] tbody').nth(0));

  await evaluator.go('/queue');
  await still(evaluator, 'evaluation-queue');
  // Two versions of a report take a supervisor's decision in between, so the page gets that answer.
  const report = { mediaType: 'application/pdf', bytes: 48_000, filedBy: 'DEMO-EVALUATOR', canReview: false, openedByMe: false };
  await evaluator.page.route('**/api/workspace/cases/DEMO-001/packet', route => route.fulfill({ json: {
    caseId: 'DEMO-001', childName: 'Maya Example', isOpen: true, files: true, reviews: false, checklistId: null, checklistOpenedByMe: false,
    items: [{ kind: 'mde_report', conditional: false, restricted: false, canFile: true, verifiedElsewhere: false, canSetRequirement: false, requirement: null,
      documents: [{ ...report, id: '2'.repeat(32), previousId: '1'.repeat(32), status: 'waiting', filedAt: '2026-10-26T14:00:00Z', reviewerCurrent: false, review: null, openings: [] },
        { ...report, id: '1'.repeat(32), previousId: null, status: 'replaced', filedAt: '2026-10-20T14:00:00Z', reviewerCurrent: true, openings: [],
          review: { decision: 'verified', reason: 'The report names the child and is signed', by: 'DEMO-REVIEWER', at: '2026-10-21T15:00:00Z' } }] }]
  } }), { times: 1 });
  await evaluator.go('/cases/DEMO-001/packet');
  const packet = evaluator.page.locator('[data-packet-item=mde_report]');
  await packet.getByText('History').click();
  await still(evaluator, 'evaluation-packet', packet);
  await evaluator.go('/cases/DEMO-001/coordinator');
  await evaluator.alert('You do not have access to this case.');
  await still(evaluator, 'refused-access');

  const v = supervisor.page;
  await supervisor.go('/queue');
  await v.getByLabel('Show only cases needing attention').uncheck();
  await still(supervisor, 'supervision-queue');
  await supervisor.go('/cases/DEMO-001/supervision');
  const form = v.locator('form').filter({ has: supervisor.button('Start coverage') });
  await form.getByRole('combobox', { name: 'Coordinator' }).selectOption('DEMO-COORD-B');
  await form.getByLabel('Coverage ends').fill(localInput(8 * 60));
  await form.getByLabel('Reason').fill('Planned absence this afternoon');
  await still(supervisor, 'coverage', [panel(supervisor, 'Open tasks of the primary coordinator'), panel(supervisor, 'Temporary coverage')]);
  await supervisor.go('/cases/DEMO-001/billing-review');
  await v.locator('tr[data-event-id=E01]').getByRole('button', { name: 'Confirm time' }).click();
  const confirm = v.getByRole('form', { name: 'Confirm E01' });
  await confirm.getByLabel('Source reference').fill('Call log, October 26');
  await confirm.getByRole('checkbox').check();
  await still(supervisor, 'confirm-time', [v.locator('table[aria-label="Billable activity"] thead'), v.locator('tr[data-event-id=E01]'), confirm]);
  await still(supervisor, 'billing-review', panel(supervisor, 'Billing lines'));

  const p = admin.page;
  await admin.go('/policy-values');
  await p.getByRole('button', { name: 'Propose a change to Service coordination rate' }).click();
  await p.getByLabel('Dollars for each unit').fill('21.50');
  await p.getByLabel('Source document').fill('Synthetic rate letter');
  await p.getByLabel('Page or section').fill('Page 1');
  await p.getByLabel('Applies from').fill('2027-07-01');
  await p.getByLabel('Kind of value').selectOption('invented');
  await admin.button('Send for approval').click();
  await admin.sees('Service coordination rate was sent for approval.');
  await supervisor.go('/policy-values');
  await still(supervisor, 'policy-values', panel(supervisor, 'Waiting for approval'));

  await coordinator.go('/cases/DEMO-001/documents');
  await coordinator.button('Ask for a document').click();
  await c.getByLabel('Kind of document').selectOption('progress_report');
  await c.getByLabel('What you need').fill('Occupational therapy progress report');
  await c.getByLabel('Who must provide it').fill('Synthetic therapist');
  await coordinator.button('Save request').click();
  const request = c.locator('[data-request]');
  await request.getByRole('button', { name: /^Record as sent/ }).click();
  const today = await request.getByLabel('Sent on').getAttribute('max');
  await request.getByLabel('Sent on').fill(today);
  await request.getByRole('button', { name: 'Record as sent' }).click();
  await request.getByRole('button', { name: /^File the answer/ }).click();
  await c.getByLabel('File', { exact: true }).setInputFiles({ name: 'letter.pdf', mimeType: 'application/pdf',
    buffer: Buffer.from('%PDF-1.7\nSynthetic letter') });
  await c.getByLabel('Short description').fill('Letter from the therapist');
  await c.getByLabel('Received on').fill(today);
  await coordinator.button('File document').click();
  await coordinator.sees('The document was filed.');
  await supervisor.go('/cases/DEMO-001/documents');
  await Promise.all([v.waitForEvent('download'), v.getByRole('button', { name: /^Open original of/ }).click()]);
  await v.getByLabel('What this document really is').selectOption('other');
  await v.getByLabel('What you checked').fill('This is a letter without progress data');
  await still(supervisor, 'documents', [panel(supervisor, 'Requests'), panel(supervisor, 'Documents')]);

  await coordinator.go('/cases/DEMO-001/documents');
  await coordinator.button('File a document').click();
  await c.getByLabel('File', { exact: true }).setInputFiles({ name: 'visit.pdf', mimeType: 'application/pdf',
    buffer: Buffer.from('%PDF-1.7\nSynthetic visit record') });
  await c.getByLabel('What you think it is').selectOption('attendance_page');
  await c.getByLabel('Short description').fill('Record of the first visit');
  await c.getByLabel('Received on').fill(today);
  await coordinator.button('File document').click();
  await coordinator.sees('The document was filed.');
  await supervisor.go('/cases/DEMO-001/documents');
  const record = v.locator('[data-document]').filter({ hasText: 'Record of the first visit' });
  await Promise.all([v.waitForEvent('download'), record.getByRole('button', { name: /^Open original/ }).click()]);
  await record.getByLabel('What this document really is').selectOption('attendance_page');
  await record.getByLabel('What you checked').fill('Signed record of one visit');
  await record.getByRole('button', { name: 'Record decision' }).click();
  await supervisor.sees('your decision was recorded.');
  await v.getByRole('link', { name: 'Evidence', exact: true }).click();
  const visit = v.locator('[data-evidence="stage|verified_first_visit|SVC-DEMO-OT"]');
  await visit.getByRole('button', { name: /^Review:/ }).click();
  await visit.getByLabel('Document', { exact: true }).selectOption({ index: 1 });
  await visit.getByLabel('Does it prove this?').selectOption('verified');
  await visit.getByLabel('Visit started').fill('2026-10-27T10:00');
  await visit.getByLabel('Visit ended').fill('2026-10-27T10:45');
  await visit.getByLabel('What you checked').fill('Times and signatures on the record');
  await still(supervisor, 'evidence', visit);
  await v.getByText('Name a person from a document', { exact: true }).click();
  await v.getByLabel('Document that names the person').selectOption({ index: 1 });
  await v.getByLabel('Full name, as the document shows it').fill('Avery Example');
  await v.getByRole('button', { name: 'Name this person' }).click();
  await supervisor.sees('Avery Example is linked to this case.');
  await v.getByText("Review a person's authority", { exact: true }).click();
  await v.getByLabel('Person', { exact: true }).selectOption('PRN-001');
  await v.getByLabel('Service', { exact: true }).selectOption('SVC-DEMO-OT');
  await v.getByLabel('Purpose', { exact: true }).selectOption('cpse_transition');
  await v.getByRole('button', { name: 'Start review' }).click();
  const authority = v.getByRole('form', { name: 'Authority of Avery Example' });
  await authority.getByLabel('Document', { exact: true }).selectOption({ index: 1 });
  await authority.getByLabel(/^Relationship to the child/).selectOption('parent');
  await authority.getByLabel('May this person decide?').selectOption('authorized');
  await authority.getByLabel('From this day').fill('2026-10-01');
  await authority.getByLabel('What you checked').fill('The record names the parent and is signed');
  await still(supervisor, 'decision-maker', authority);

  await coordinator.go('/referrals');
  await coordinator.button('Enter a referral').click();
  await c.getByLabel('Referral document').setInputFiles({ name: 'referral.pdf', mimeType: 'application/pdf',
    buffer: Buffer.from('%PDF-1.7\nSynthetic referral') });
  await c.getByLabel("Child's name").fill('Rowan Example');
  await c.getByLabel('Referral date').fill('2026-12-01');
  await c.getByLabel('Birth date').fill('2025-02-14');
  await c.getByLabel('EI number').fill('SYNTHETIC-2041');
  await coordinator.button('Save referral').click();
  await coordinator.sees('The referral was saved.');
  await supervisor.go('/referrals');
  const referral = v.locator('[data-referral]');
  await Promise.all([v.waitForEvent('download'), referral.getByRole('button', { name: /^Open original/ }).click()]);
  await referral.getByLabel('Your decision').selectOption('verified');
  await referral.getByLabel('First coordinator').selectOption('OSC-001');
  await referral.getByLabel('What you compared').fill('Name, birth date and number match the document');
  await still(supervisor, 'referral', referral);

  await coordinator.go('/cases/DEMO-001/family');
  await c.getByLabel('Result').selectOption('problem');
  await c.getByLabel('What is wrong').fill('The family has no permanent address yet');
  await still(coordinator, 'assignment-check', c.locator('section.panel', { has: c.locator('[data-assignment-check]') }));
  for (const [button, street, from] of [['Add address', '1 Synthetic Street', '2026-01-01'],
    ['Record a change of the address', '2 Synthetic Street', '2026-12-01']]) {
    await c.getByRole('button', { name: button }).click();
    await c.getByLabel('Street and number').fill(street);
    await c.getByLabel('City', { exact: true }).fill('Brooklyn');
    await c.getByLabel('ZIP code').fill('11201');
    await c.getByLabel('True since').fill(from);
    await c.getByLabel('Who told you, and how').fill('Parent, by phone');
    await coordinator.button('Save').click();
    await coordinator.sees('Saved. Earlier entries stay in the history.');
  }
  await still(coordinator, 'family-address', c.locator('section.panel', { has: c.locator('[data-plan-address]') }));
  await coordinator.button('Correct the name').click();
  await c.getByLabel('Full name, as the document shows it').fill('Maya Sample');
  await c.getByLabel('Verified document that shows it').selectOption({ index: 1 });
  await c.getByLabel('Why the name changes').fill('The family name was wrong on the referral');
  await coordinator.button('Send for approval').click();
  await coordinator.sees('The correction was sent.');
  await supervisor.go('/cases/DEMO-001/family');
  const correction = v.locator('[data-correction]');
  await Promise.all([v.waitForEvent('download'), correction.getByRole('button', { name: /^Open original/ }).click()]);
  await correction.getByLabel('Your decision').selectOption('approved');
  await correction.getByLabel('What you checked').fill('The record shows this name');
  await still(supervisor, 'name-correction', correction);

  // The demo case has its plan already, so the page gets the answer of a new case.
  await v.route('**/api/workspace/cases/DEMO-001/plan', route => route.fulfill({ json: {
    caseId: 'DEMO-001', childName: 'Maya Example', isOpen: true, today: '2026-10-26', referralDate: '2026-09-01', hasAccess: true,
    hasPlan: false, canEnter: false, documents: [], waiting: [], authorizationDocuments: [], authorizations: [], canOffer: false, offers: [], entries: [{
      id: '1'.repeat(32), status: 'pending', signedOn: '2026-10-12', effectiveFrom: '2026-10-12', effectiveTo: null,
      outcomes: ['Maya asks for a snack by pointing or with a word'], enteredBy: 'OSC-001', enteredAt: '2026-10-26T13:00:00Z', canReview: true, review: null,
      document: { id: '2'.repeat(32), label: 'Signed plan', mediaType: 'application/pdf', openedByMe: true },
      services: [
        { discipline: 'speech', accepted: true, weeklyVisits: 2, minutes: 30, mode: 'home', location: null,
          authorization: { number: 'AUTH-1', startsOn: '2026-10-12', endsOn: '2027-01-31', units: 40 } },
        { discipline: 'occupational_therapy', accepted: false, weeklyVisits: 1, minutes: 45, mode: 'home', location: null, authorization: null }]
    }] } }), { times: 1 });
  await supervisor.go('/cases/DEMO-001/plan');
  const plan = v.locator('[data-plan-entry]');
  await plan.getByLabel('Your decision').selectOption('approved');
  await plan.getByLabel('What you checked').fill('Outcomes, services and dates match the original');
  await still(supervisor, 'family-plan', plan);

  const read = { id: '1'.repeat(32), filedAt: '2026-10-20T14:00:00Z', status: 'verified', replaced: false, verifiedBy: 'DEMO-REVIEWER', reviewerCurrent: true };
  const nothing = { restricted: false, versions: [] };
  await v.route('**/api/workspace/cases/DEMO-001/findings', route => route.fulfill({ json: {
    caseId: 'DEMO-001', childName: 'Maya Example', isOpen: true, reviews: true, candidates: [], access: nothing, familyChoice: nothing,
    team: { restricted: false, versions: [{ ...read, id: '2'.repeat(32), canRecord: false, record: {
      disciplines: ['speech'], members: [{ accountId: 'DEMO-EVALUATOR', discipline: 'speech', qualification: 'Team plan, page 1' }],
      finding: 'The plan names one evaluator for speech', by: 'DEMO-REVIEWER', at: '2026-10-21T15:00:00Z', current: true } }] },
    report: { restricted: false, versions: [{ ...read, canRecord: true, record: { domains: [], sources: [], conclusion: null } }] }
  } }), { times: 1 });
  await supervisor.go('/cases/DEMO-001/findings');
  const conclusion = v.locator('[data-finding=conclusion]');
  await conclusion.getByLabel('What did the team conclude?').selectOption('eligible');
  await conclusion.getByLabel('Does the report support it?').selectOption('verified');
  await conclusion.getByLabel('What you checked').fill('All members signed the conclusion on page 6');
  await still(supervisor, 'findings', conclusion);

  const planned = (id, start, state, outcome = null) => ({ id: id.repeat(32), start, minutes: 90, place: 'home', evaluatorId: 'DEMO-EVALUATOR',
    plannedBy: 'OSC-001', plannedAt: '2026-10-01T14:00:00Z', state, canCancel: outcome === null, canComplete: false, outcome });
  const cancelled = { outcome: 'cancelled', cancelledBy: 'family', note: 'The parent called to move the visit', by: 'OSC-001', at: '2026-10-05T13:00:00Z' };
  await c.route('**/api/workspace/cases/DEMO-001/visits', route => route.fulfill({ json: {
    caseId: 'DEMO-001', childName: 'Maya Example', isOpen: true, plans: false, evaluates: false, reviews: false, evaluators: ['DEMO-EVALUATOR'],
    counts: { planned: 0, completed: 0, cancelled: 2, uncertain: 1 }, reports: null, flags: null,
    visits: [planned('3', '2026-10-21T14:00:00Z', 'uncertain'), planned('2', '2026-10-14T14:00:00Z', 'cancelled', cancelled),
      planned('1', '2026-10-07T14:00:00Z', 'cancelled', cancelled)]
  } }), { times: 1 });
  await coordinator.go('/cases/DEMO-001/visits');
  await still(coordinator, 'visits', c.locator('section.panel').first());

  const recorded = (event, occurredOn, reference) => ({ event, occurredOn, reference, note: null, by: 'OSC-001', at: `${occurredOn}T15:00:00Z` });
  await c.route('**/api/workspace/cases/DEMO-001/submission', route => route.fulfill({ json: {
    caseId: 'DEMO-001', childName: 'Maya Example', isOpen: true, records: true, openDeliveries: 1,
    reports: [{ documentId: '2'.repeat(32), filedAt: '2026-10-22T14:00:00Z', status: 'verified', current: true, ready: true, next: [],
      events: [recorded('submitted', '2026-10-23', 'EIO-2026-0412'), recorded('accepted', '2026-10-27', 'EIO-2026-0412'),
        recorded('distributed', '2026-10-28', 'EIO-2026-0412')],
      delivery: { sent: { occurredOn: '2026-10-28', method: 'mail', recipient: 'Avery Example', note: 'The report and its summary',
        by: 'OSC-001', at: '2026-10-28T15:00:00Z' } }, deliveryOpen: true }]
  } }), { times: 1 });
  await coordinator.go('/cases/DEMO-001/submission');
  await still(coordinator, 'submission', c.locator('section.panel').first());

  const changeStep = (step, occurredOn, reference) => ({ step, occurredOn, reference, note: null, rightsFollowUp: null, by: 'OSC-001', at: `${occurredOn}T15:00:00Z` });
  await c.route('**/api/workspace/cases/DEMO-001/changes', route => route.fulfill({ json: {
    caseId: 'DEMO-001', hasAccess: true, childName: 'Maya Example', isOpen: true, today: '2026-12-01', records: true,
    plan: { id: 'IFSP-001', version: 1, effectiveFrom: '2026-10-12', effectiveTo: '2027-04-11' }, services: [], documents: [], billingFlags: [],
    requests: [{ id: '3'.repeat(32), kind: 'frequency', serviceId: 'SVC-001', discipline: 'speech', planVersion: 1, askedBy: 'Parent, Avery Example',
      askedOn: '2026-11-18', reason: 'Two visits a week are too tiring', currentDelivery: 'Two speech visits a week at home',
      requested: 'One speech visit a week', weeklyVisits: 1, familyPriority: 'Fewer visits during the winter', wantedFrom: '2027-01-04',
      enteredBy: 'OSC-001', enteredAt: '2026-11-18T15:00:00Z', status: 'approved', waitingFor: 'plan_change_effective', open: false, next: [],
      steps: [changeStep('submitted', '2026-11-19', 'EIOD-2026-0981'), changeStep('approved', '2026-11-26', 'EIOD-2026-0981-D')], canEnterOfficial: false,
      official: { id: '4'.repeat(32), status: 'approved', effectiveOn: '2027-01-04', frequency: '1x weekly', weeklyVisits: 1, minutes: 30, mode: 'home',
        location: 'home', authorizationEndsOn: '2027-04-11', authorizationUnits: 20, enteredBy: 'OSC-001', enteredAt: '2026-11-28T15:00:00Z',
        planDocument: { id: '5'.repeat(32), label: 'Official plan, version 2', kind: 'family_plan', mediaType: 'application/pdf', openedByMe: false },
        authorizationDocument: { id: '6'.repeat(32), label: 'Official authorization', kind: 'authorization', mediaType: 'application/pdf', openedByMe: false },
        consent: 'counts', canReview: false, canPutInEffect: true, effect: null,
        review: { decision: 'approved', finding: 'Both originals match the request and the consent', by: 'DEMO-REVIEWER', at: '2026-11-30T15:00:00Z' } } }]
  } }), { times: 1 });
  await coordinator.go('/cases/DEMO-001/changes');
  await still(coordinator, 'plan-changes', c.locator('[data-change-request]').first());

  await c.route('**/api/workspace/cases/DEMO-001/follow-up', route => route.fulfill({ json: {
    caseId: 'DEMO-001', hasAccess: true, childName: 'Maya Example', isOpen: true, today: '2027-03-20', records: true, followsConsent: true,
    plan: { id: 'IFSP-001', version: 1, effectiveFrom: '2026-10-12', effectiveTo: '2027-04-11' }, services: [{ id: 'SVC-001', discipline: 'speech' }],
    reviews: [{ planId: 'IFSP-001', kind: 'annual', dueOn: '2027-04-11', bookedOn: '2027-04-02', heldOn: null, status: 'booked',
      steps: [{ step: 'booked', occurredOn: '2027-04-02', note: 'At home, with the speech provider', by: 'OSC-001', at: '2027-03-15T15:00:00Z' }] }],
    reports: [{ id: '7'.repeat(32), serviceId: 'SVC-001', discipline: 'speech', askedOf: 'Synthetic Speech Agency', askedOn: '2027-03-10',
      reason: 'for the yearly review', enteredBy: 'OSC-001', status: 'asked', receivedOn: null, receivedNote: null }],
    withdrawals: [{ consentId: 'CONSENT-2', serviceId: 'SVC-001', discipline: 'speech', purpose: 'telehealth', withdrawnOn: '2027-03-20',
      recordedOn: '2027-03-20', followUp: null }]
  } }), { times: 1 });
  await c.route('**/api/workspace/cases/DEMO-001/service-visits', route => route.fulfill({ json: {
    caseId: 'DEMO-001', hasAccess: true, childName: 'Maya Example', isOpen: true, today: '2027-04-23', records: true,
    services: [{ id: 'SVC-001', discipline: 'speech', firstVisitOn: null, startStatus: 'draft', canFile: false,
      startSteps: [{ step: 'draft', occurredOn: '2027-04-20', reference: null, note: null, by: 'OSC-001', at: '2027-04-20T15:00:00Z' }],
      leave: [{ id: '8'.repeat(32), provider: 'Synthetic Speech Agency', startsOn: '2027-05-10', endsOn: null, note: 'The therapist told the coordinator',
        status: 'planned', by: 'OSC-001', at: '2027-04-21T15:00:00Z' }],
      missed: 2, madeUp: 1,
      visits: [{ id: '9'.repeat(32), missedOn: '2027-04-08', reason: 'No therapist during the gap', by: 'OSC-001',
          makeUp: { heldOn: '2027-04-22', reference: 'Attendance sheet 12', by: 'OSC-001', at: '2027-04-22T15:00:00Z' } },
        { id: 'a'.repeat(32), missedOn: '2027-04-15', reason: 'No therapist during the gap', by: 'OSC-001', makeUp: null }],
      resumptions: [{ resumedOn: '2027-04-21', reportedBy: 'Parent, by phone', note: 'The therapist is back', by: 'OSC-001', at: '2027-04-21T16:00:00Z' }] }]
  } }), { times: 1 });
  await coordinator.go('/cases/DEMO-001/service-visits');
  await still(coordinator, 'service-visits', c.locator('section.panel').first());

  await c.route('**/api/workspace/cases/DEMO-001/transition', route => route.fulfill({ json: {
    caseId: 'DEMO-001', hasAccess: true, childName: 'Maya Example', isOpen: true, today: '2027-03-12', records: true, referralDate: '2026-09-01',
    notification: { status: 'objection_period_running', allowedFrom: '2027-04-02', notifiedAt: null },
    notices: [{ id: 'b'.repeat(32), givenOn: '2027-03-02', method: 'in_person', note: 'Explained at the home visit' }],
    objections: [], steps: [], permissions: [], transfers: [],
    closing: { facts: [], reason: null, requestedOn: null, officialExit: null, foundIneligible: false, gate: 'closing_reason_required', continues: false, eiEndsOn: null },
    summary: { conferenceInvited: false, conferenceHeld: false, referralSigned: false, referralDeclined: false, decision: null, preschoolStartOn: null }
  } }), { times: 1 });
  await coordinator.go('/cases/DEMO-001/transition');
  await still(coordinator, 'transition', c.locator('section.panel').first());

  await coordinator.go('/cases/DEMO-001/follow-up');
  await still(coordinator, 'follow-up', c.locator('section.panel').first());

  await c.route('**/api/workspace/cases/DEMO-001/consents', route => route.fulfill({ json: {
    caseId: 'DEMO-001', childName: 'Maya Example', isOpen: true, today: '2026-10-26', referralDate: '2026-09-01', hasAccess: true, canEnter: true,
    services: [], documents: [], entries: [], consents: [{
      id: 'CONSENT-1', serviceId: 'SVC-1', discipline: 'speech', purpose: 'provider_search', recipients: ['Synthetic Speech Agency'],
      fields: ['service_needs', 'contact_details'], channel: 'written', signer: 'Avery Example', signedOn: '2026-10-12', withdrawnOn: null, status: 'current'
    }] } }), { times: 1 });
  await coordinator.go('/cases/DEMO-001/consents');
  const consent = c.locator('[data-consent]');
  await consent.getByRole('button', { name: /^Withdraw consent/ }).click();
  await consent.getByLabel('The family said so on').fill('2026-10-26');
  await consent.getByLabel('Who told you, and how').fill('Avery Example, by phone');
  await still(coordinator, 'consents', consent);

  const b = biller.page;
  await biller.go('/queue');
  await still(biller, 'billing-queue');
  await biller.go('/billing/lines/DEMO-LINE-001');
  await still(biller, 'billing-line');
  await act(s, biller, 'Validate eligibility', { 'Registered evidence': 1 });
  await act(s, biller, 'Review for release', { 'Registered evidence': 1 });
  await act(s, biller, 'Record submission', { 'Registered evidence': 1, 'Submission approval': 1 });
  await supervisor.go('/cases/DEMO-001/billing-review');
  await act(s, biller, 'Record delivery', { 'Delivery reference': 'DELIVERY-01', 'Sent to': 'Synthetic payer portal' });
  const line = v.locator('tbody[data-line-id=DEMO-LINE-001]');
  await supervisor.button('Confirm remittance', line).click();
  await line.getByLabel('Remittance reference').fill('REMITTANCE-01');
  await line.getByLabel('Amount paid').fill('38.18');
  await line.getByLabel('Source reference').fill('Synthetic remittance advice');
  await line.locator('button[type=submit]').click();
  await supervisor.sees(/Nothing was saved\./);
  await still(supervisor, 'refused-save', v.locator('#main-content > *').first());
  await biller.go('/billing/lines/DEMO-LINE-003');
  await still(biller, 'billing-difference');

  await admin.go('/admin/accounts');
  await still(admin, 'accounts');
  await still(admin, 'admin-history', panel(admin, 'Administrative history'));
  await admin.go('/admin/emergency');
  await admin.page.getByLabel('Case reference').fill('DEMO-001');
  await admin.page.getByLabel('Recipient account ID').fill('DEMO-COORD-B');
  await admin.page.getByLabel('Justification').fill('Coordinator unreachable, deadline today');
  await still(admin, 'emergency-grant', admin.page.locator('form.operational-form'));
  await admin.button('Issue emergency grant').click();
  await admin.button('Revoke grant').waitFor();
  await second.go('/emergency');
  await second.button('Open restricted summary').click();
  await second.sees('Restricted coordination summary');
  await still(second, 'emergency-summary');
  console.log('EISC_GUIDE_STILLS_PASS');
} catch (error) {
  console.error(error);
  for (const guest of company?.run.people ?? []) await guest.page.screenshot({ path: `/tmp/still-${guest.label}.png` }).catch(() => undefined);
  process.exitCode = 1;
} finally { await company?.close().catch(() => undefined); environment.stop(); }
