// The people of the walkthrough. Everyone sets up an account and signs in for
// real, over HTTPS with an authenticator code, as in tests/interactive.
import { randomBytes } from 'node:crypto';
import { join } from 'node:path';
import { Api, Person, Run, setting, sql } from '../../../tests/interactive/harness.mjs';
import { freePort } from './environment.mjs';

const secretWord = () => randomBytes(12).toString('hex');
// The harness checks accessibility along the way. The guides only show the pages.
class Guest extends Person { async accessible() {} }

export async function openCompany({ headless = true, view = { width: 1280, height: 800 }, scale = 1 } = {}) {
  const port = await freePort();
  const origin = `https://127.0.0.1:${port}`;
  const work = setting('EISC_INTERACTIVE_DIRECTORY');
  const api = new Api({ origin, args: ['--Agency:Id=AGY-A', '--Features:AiEnabled=false', '--DemoMode=false',
    '--Api:BindAddress=127.0.0.1', `--Blobs:RootPath=${join(work, 'blobs')}`,
    '--BrowserAuth:Enabled=true', `--BrowserAuth:Origin=${origin}`,
    '--BrowserAuth:DataMode=synthetic', `--BrowserAuth:KeyPath=${join(work, 'browser.key')}`,
    `--BrowserAuth:WebRoot=${setting('EISC_INTERACTIVE_WEB_ROOT')}`,
    `--Api:ServerCertificatePath=${join(work, 'server.pfx')}`,
    `--Api:ClientBindingsPath=${join(work, 'client-bindings.json')}`] });
  const run = new Run('guides', api);
  run.browser = await launch(headless);
  api.probe = (await run.browser.newContext({ ignoreHTTPSErrors: true })).request;
  await api.open();
  await api.start();

  const person = async (label, account) => {
    const guest = new Guest(run, label, account);
    guest.context = await run.browser.newContext({ ignoreHTTPSErrors: true, serviceWorkers: 'block', viewport: view, deviceScaleFactor: scale, locale: 'en-US', timezoneId: 'America/New_York' });
    guest.page = await guest.context.newPage();
    guest.page.setDefaultTimeout(15000);
    run.people.push(guest);
    return guest;
  };

  sql(`SELECT set_config('eisc.agency_id','AGY-A',false);
    UPDATE user_account SET roles=ARRAY['coordinator'] WHERE id='OSC-001';`);
  const admin = await person('administrator', { username: 'm16-admin', password: setting('EISC_INTERACTIVE_ADMIN_PASSWORD'),
    secret: Buffer.from(setting('EISC_INTERACTIVE_ADMIN_SECRET'), 'base64') });
  return { run, admin, person, close: async () => { await run.browser.close(); await run.api.close(); } };
}

async function launch(headless) {
  const { createRequire } = await import('node:module');
  const { chromium } = createRequire(join(import.meta.dirname, '../../../tests/interactive/harness.mjs'))('playwright-core');
  const executablePath = process.env.EISC_INTERACTIVE_BROWSER_PATH;
  return chromium.launch({ headless, ...executablePath ? { executablePath } : { channel: 'msedge' } });
}

// Resets the seeded accounts, creates the evaluator and signs everybody in.
export async function hire({ admin, person }) {
  const seeded = { coordinator: 'OSC-001', supervisor: 'DEMO-REVIEWER', biller: 'DEMO-BILLER', second: 'DEMO-COORD-B' };
  const people = {};
  const { page } = admin;
  await admin.go('/queue');
  await admin.signIn();
  await admin.go('/admin/accounts');
  const temporary = {};
  const enrol = async (role, username) => {
    people[role] = await person(role, { username, password: secretWord() });
    temporary[role] = secretWord();
    return temporary[role];
  };

  const first = await enrol('evaluator', 'demo-evaluator');
  await page.getByLabel('Username').fill('demo-evaluator');
  await page.getByLabel('Account ID (permanent, shown in records)').fill('DEMO-EVALUATOR');
  await page.getByLabel('Role').selectOption('evaluator');
  await page.getByLabel(/^Temporary password/).fill(first);
  await page.getByLabel('Repeat the temporary password').fill(first);
  await admin.button('Create account').click();
  await admin.sees('demo-evaluator was created.');
  for (const [role, id] of Object.entries(seeded)) {
    const username = sql(`SELECT username FROM user_account WHERE id='${id}'`);
    const word = await enrol(role, username);
    await page.locator(`tr[data-account="${id}"]`).getByRole('button', { name: /^(Reset credentials|New temporary password)$/ }).click();
    await page.locator('#reset-temporary').fill(word);
    await page.locator('#reset-repeat').fill(word);
    await page.getByRole('button', { name: /^Confirm:/ }).click();
    await admin.sees(`${username} was reset.`);
  }
  // One at a time: the service limits how often passwords are checked at once.
  for (const [role, guest] of Object.entries(people)) {
    await guest.setUp(temporary[role]);
    await guest.signIn();
  }
  return people;
}

// The assignments that supervision, billing and evaluation need.
export async function assign({ admin }) {
  const { page } = admin;
  await admin.go('/admin/assignments');
  await page.getByLabel('Exact case ID').fill('DEMO-001');
  await admin.button('Open case').click();
  for (const [scope, label, id] of [['coordination_assignment', 'Supervisor', 'DEMO-REVIEWER'], ['evaluation', 'Evaluator', 'DEMO-EVALUATOR']]) {
    const panel = page.locator(`[data-access-scope=${scope}]`);
    await panel.getByLabel(label).selectOption(id);
    await admin.button('Grant access', panel).click();
    await admin.sees(`Access granted to ${id}.`);
  }
}
