// Shared by the interactive acceptance journeys: starts the API, opens one
// isolated browser per person, and watches everything the browser reports.
import assert from 'node:assert/strict';
import { createHmac } from 'node:crypto';
import { spawn, spawnSync } from 'node:child_process';
import { appendFileSync, closeSync, mkdirSync, openSync, readFileSync, writeFileSync } from 'node:fs';
import { format } from 'node:util';
import { createRequire } from 'node:module';
import { createConnection, createServer } from 'node:net';
import { join } from 'node:path';
import { connect as connectTls, createServer as createTlsServer } from 'node:tls';
import { setTimeout as delay } from 'node:timers/promises';
import { chromium } from 'playwright-core';

const axeSource = readFileSync(createRequire(import.meta.url).resolve('axe-core/axe.min.js'), 'utf8');
const wcag = ['wcag2a', 'wcag2aa', 'wcag21a', 'wcag21aa', 'wcag22aa'];

export function setting(name) {
  const value = process.env[name];
  assert.ok(value, `Missing setting ${name}. Start this through Invoke-InteractiveAcceptance.ps1.`);
  return value;
}

export function base32(text) {
  let bits = '';
  for (const letter of text.replace(/[\s=]/g, '')) {
    const value = 'ABCDEFGHIJKLMNOPQRSTUVWXYZ234567'.indexOf(letter);
    assert.ok(value >= 0, 'The setup key is not Base32.');
    bits += value.toString(2).padStart(5, '0');
  }
  return Buffer.from(bits.match(/.{8}/g).map(byte => Number.parseInt(byte, 2)));
}

function codeAt(secret, step) {
  const counter = Buffer.alloc(8);
  counter.writeBigUInt64BE(BigInt(step));
  const mac = createHmac('sha1', secret).update(counter).digest();
  const value = mac.readUInt32BE(mac[19] & 15) & 0x7fffffff;
  return String(value % 1000000).padStart(6, '0');
}

// The password comes from PGPASSWORD, which only this run's processes inherit,
// so that it never appears in a process list.
export function sql(text) {
  const result = spawnSync(setting('EISC_INTERACTIVE_PSQL'), ['-h', '127.0.0.1', '-U', 'postgres',
    '-d', setting('EISC_INTERACTIVE_DATABASE'), '-X', '-q', '-tA', '-v', 'ON_ERROR_STOP=1'],
  { input: text, encoding: 'utf8' });
  assert.equal(result.status, 0, `Database step failed: ${result.stderr}`);
  return result.stdout.trim();
}

// Passes connections on to another local port.
class Relay {
  constructor(port, listen, dial) { Object.assign(this, { port, listen, dial, sockets: new Set() }); }

  async connect() {
    this.server = this.listen(client => {
      const upstream = this.dial();
      for (const [from, to] of [[client, upstream], [upstream, client]]) {
        from.setNoDelay(true);
        this.sockets.add(from);
        from.on('error', () => undefined);
        from.on('close', () => { this.sockets.delete(from); to.destroy(); });
        from.pipe(to);
      }
    });
    await new Promise((resolve, reject) => {
      this.server.once('error', reject);
      this.server.listen(this.port, '127.0.0.1', resolve);
    });
    this.port = this.server.address().port;
  }

  async disconnect() {
    const closed = new Promise(resolve => this.server.close(resolve));
    for (const socket of this.sockets) socket.destroy();
    await closed;
  }
}

async function freePort() {
  const server = createServer();
  await new Promise((resolve, reject) => { server.once('error', reject); server.listen(0, '127.0.0.1', resolve); });
  const { port } = server.address();
  await new Promise(resolve => server.close(resolve));
  return port;
}

export class Api {
  constructor({ origin, args }) {
    const { port, protocol } = new URL(origin);
    const connection = setting('ConnectionStrings__RuntimeDb');
    const databasePort = Number(connection.match(/Port=(\d+)/)[1]);
    // The API reaches PostgreSQL through a relay. Closing it looks to the API
    // exactly like a stopped PostgreSQL, without touching the real service.
    const database = new Relay(0, createServer, () => createConnection({ host: '127.0.0.1', port: databasePort }));
    Object.assign(this, { origin, port: Number(port), secure: protocol === 'https:', args, connection, database, process: null });
  }

  // The API asks every client for an optional certificate. If this computer has
  // a personal one, the browser stops at a window to choose it, which nobody can
  // answer here. So the browser reaches the API through HTTPS that does not ask.
  async open() {
    await this.database.connect();
    this.apiPort = this.secure ? await freePort() : this.port;
    if (!this.secure) return;
    const file = name => readFileSync(join(setting('EISC_INTERACTIVE_DIRECTORY'), name));
    const own = { cert: file('browser.pem'), key: file('browser-key.pem'), passphrase: setting('EISC_INTERACTIVE_CERTIFICATE_PASSWORD') };
    const ca = file('server.pem');
    this.front = new Relay(this.port, accept => createTlsServer(own, accept),
      () => connectTls({ host: '127.0.0.1', port: this.apiPort, ca }));
    await this.front.connect();
  }

  async close() {
    await this.stop();
    for (const relay of [this.front, this.database]) await relay?.disconnect().catch(() => undefined);
  }

  async start() {
    const log = openSync(join(setting('EISC_INTERACTIVE_DIRECTORY'), 'api.log'), 'a');
    this.process = spawn(setting('EISC_INTERACTIVE_DOTNET'), [setting('EISC_INTERACTIVE_API'), ...this.args, `--Api:Port=${this.apiPort}`], {
      stdio: ['ignore', log, log], windowsHide: true,
      env: { ...process.env, ConnectionStrings__RuntimeDb: this.connection.replace(/Port=\d+/, `Port=${this.database.port}`) }
    });
    closeSync(log);
    for (let attempt = 0; attempt < 120; attempt++) {
      assert.equal(this.process.exitCode, null, 'The API stopped during startup. See api.log.');
      if (await this.healthy()) return;
      await delay(500);
    }
    throw new Error('The API did not start within a minute.');
  }

  async healthy() {
    // Node's fetch cannot accept the run's own certificate, so ask the browser.
    if (!this.probe) return false;
    try { return (await this.probe.get(`${this.origin}/health`, { timeout: 2000 })).ok(); } catch { return false; }
  }

  async stop() {
    if (!this.process || this.process.exitCode !== null) return;
    const ended = new Promise(resolve => this.process.once('exit', resolve));
    this.process.kill('SIGKILL');
    await ended;
  }
}

export class Run {
  constructor(name, api) {
    Object.assign(this, { name, api, people: [], unexplained: [], accessibility: [], outside: [], checked: new Set(), step: 'startup',
      addresses: new Set() });
    this.output = setting('EISC_INTERACTIVE_RESULTS');
    mkdirSync(this.output, { recursive: true });
    // What the walkthrough prints is kept as a log, which the run scans for child details afterwards (M27 part 6).
    const log = join(this.output, `walkthrough-${name}.log`);
    for (const level of ['log', 'error']) {
      const write = console[level].bind(console);
      console[level] = (...items) => { appendFileSync(log, format(...items) + '\n'); write(...items); };
    }
  }

  async open() {
    const executablePath = process.env.EISC_INTERACTIVE_BROWSER_PATH;
    this.browser = await chromium.launch(executablePath ? { executablePath } : { channel: process.env.EISC_INTERACTIVE_BROWSER ?? 'msedge' });
    this.api.probe = (await this.browser.newContext({ ignoreHTTPSErrors: true })).request;
    await this.api.open();
    await this.api.start();
  }

  async person(label, account = {}) {
    const person = new Person(this, label, account);
    await person.open();
    this.people.push(person);
    return person;
  }

  async check(name, work) {
    this.step = name;
    const started = Date.now();
    await work();
    console.log(`  ok ${name} (${((Date.now() - started) / 1000).toFixed(1)} s)`);
  }

  async finish(failure) {
    if (failure) {
      console.error(`FAILED at "${this.step}": ${failure.stack ?? failure}`);
      for (const person of this.people) {
        const file = join(this.output, `failure-${this.name}-${person.label}.png`);
        await person.page.screenshot({ path: file, fullPage: true }).catch(() => undefined);
      }
    } else {
      // Give late events a moment, so that none is lost at the end.
      await delay(500);
    }
    const report = (title, items) => {
      if (items.length === 0) return;
      console.error(`${title}: ${items.length}`);
      for (const item of items) console.error(`  ${item}`);
    };
    report('Unexplained browser errors', this.unexplained);
    report('Requests outside EISC', this.outside);
    report('Accessibility findings', this.accessibility);
    // Every address the browser asked for or showed, for the scan for child details.
    writeFileSync(join(this.output, `addresses-${this.name}.txt`), [...this.addresses].sort().join('\n') + '\n');
    await this.browser?.close();
    await this.api.close();
    return !failure && !this.unexplained.length && !this.outside.length && !this.accessibility.length;
  }
}

export class Person {
  constructor(run, label, account) {
    Object.assign(this, { run, label, expected: [], lastStep: 0 }, account);
  }

  async open() {
    this.context = await this.run.browser.newContext({
      ignoreHTTPSErrors: true, serviceWorkers: 'block',
      viewport: { width: 1280, height: 800 }, deviceScaleFactor: 1
    });
    await this.context.route('**/*', route => {
      const url = new URL(route.request().url());
      this.run.addresses.add(url.href);
      if (url.origin === this.run.api.origin) return route.fallback();
      this.run.outside.push(`${this.label}: ${url.origin}`);
      return route.abort();
    });
    this.page = await this.context.newPage();
    this.watch(this.page);
  }

  watch(page) {
    page.setDefaultTimeout(15000);
    page.on('pageerror', error => this.report(`uncaught ${error.message}`));
    page.on('console', message => {
      if (['error', 'warning'].includes(message.type()))
        this.report(`${message.text()} ${pathOf(message.location()?.url)}`.trim());
    });
    page.on('dialog', dialog => dialog.accept());
    // A route change in the app makes no request, so the address bar is recorded too.
    page.on('framenavigated', frame => { if (frame === page.mainFrame()) this.run.addresses.add(frame.url()); });
  }

  report(text) {
    // The page asks whether somebody is signed in. "No" is a refused request.
    if (/status of 401 .*\/api\/auth\/session$/.test(text)) return;
    const known = this.expected.find(item => item.pattern.test(text));
    if (known) known.seen++;
    else this.run.unexplained.push(`[${this.run.step}] ${this.label}: ${text}`);
  }

  // The browser logs every refused request. A step that provokes one says so;
  // an error that no step explains fails the run.
  async expecting(patterns, work) {
    const items = [patterns].flat().map(pattern => ({ pattern, seen: 0 }));
    this.expected.push(...items);
    try {
      const result = await work();
      for (let i = 0; i < 200 && items.some(item => item.seen === 0); i++) await delay(50);
      for (const item of items) assert.ok(item.seen > 0, `Expected browser error did not occur: ${item.pattern}`);
      await delay(150);
      return result;
    } finally { this.expected = this.expected.filter(item => !items.includes(item)); }
  }

  button(name, scope = this.page) { return scope.getByRole('button', { name, exact: true }); }
  text(value, scope = this.page) { return scope.getByText(value); }
  async sees(value, scope = this.page) { await scope.getByText(value).first().waitFor(); }
  async alert(value) { await this.page.getByRole('alert').filter({ hasText: value }).first().waitFor(); }

  async go(path) {
    await this.page.goto(this.run.api.origin + path);
    await this.settled();
  }

  // Following a link keeps the page, as a person would.
  async settled() {
    // React shows "Loading" one task after the click, so let that happen first.
    await this.page.evaluate(() => new Promise(done => requestAnimationFrame(() => setTimeout(done))));
    await this.page.waitForLoadState('networkidle');
    await this.page.waitForFunction(() => !/^(Restoring|Loading|Checking)\b/m.test(
      [...document.querySelectorAll('[role=status]')].map(item => item.textContent.trim()).join('\n')));
  }

  async code() {
    // A code works once, and the service accepts one step of clock drift.
    const now = () => Math.floor(Date.now() / 30000);
    const step = Math.max(this.lastStep + 1, now());
    while (step > now() + 1) await delay(500);
    this.lastStep = step;
    return codeAt(this.secret, step);
  }

  async setUp(temporary) {
    const { page } = this;
    await this.go('/queue');
    await this.button('Set up a new or reset account').click();
    await page.getByLabel('Username').fill(this.username);
    await page.getByLabel('Temporary password').fill(temporary);
    await this.button('Continue').click();
    this.secret = base32((await page.locator('.setup-key code').textContent()).trim());
    await this.accessible('account setup');
    await page.getByLabel('Code from your authenticator app').fill(await this.code());
    await page.getByLabel(/^New password/).fill(this.password);
    await page.getByLabel('Repeat the new password').fill(this.password);
    await this.button('Finish setup').click();
    await this.sees('Your account is ready.');
  }

  async signIn({ from } = {}) {
    if (from) await this.go(from);
    await this.page.getByLabel('Username').fill(this.username);
    await this.page.getByLabel('Password').fill(this.password);
    await this.button('Continue').click();
    await this.page.getByLabel('Verification code').fill(await this.code());
    await this.button('Verify and sign in').click();
    await this.button('Sign out').waitFor();
    await this.settled();
    await this.sees('AI OFF');
    await this.sees('SYNTHETIC');
  }

  async signOut() {
    await this.button('Sign out').click();
    await this.page.getByLabel('Username').waitFor();
  }

  // A confirmed or refused save stays on screen until the person has read it.
  async acknowledge(result = /saved\.$/) {
    await this.button('Acknowledge and return to workspace').click();
    await this.page.getByRole('status').filter({ hasText: result }).first().waitFor();
    await this.settled();
  }

  async accessible(name) {
    this.run.checked.add(name);
    for (const width of [1280, 390]) {
      await this.page.setViewportSize({ width, height: 800 });
      await this.page.evaluate(axeSource);
      const found = await this.page.evaluate(async tags =>
        (await window.axe.run(document, { runOnly: { type: 'tag', values: tags } })).violations.map(rule =>
          `${rule.id} (${rule.impact}): ${rule.help} | ${rule.nodes.length} x, first ${rule.nodes[0].target.join(' ')}`), wcag);
      // Narrow screens may scroll a table sideways, but never the whole page.
      const spill = await this.page.evaluate(() => document.documentElement.scrollWidth - window.innerWidth);
      if (spill > 1) found.push(`page is ${spill} px wider than the screen`);
      this.run.accessibility.push(...found.map(item => `${name} at ${width} px: ${item}`));
    }
    await this.page.setViewportSize({ width: 1280, height: 800 });
  }

  async screenshot(name) {
    await this.page.screenshot({ path: join(this.run.output, `${name}.png`), fullPage: true });
  }
}

function pathOf(url) {
  try { return new URL(url).pathname; } catch { return ''; }
}

// The local date and time that a datetime-local field expects.
export function localInput(offsetMinutes) {
  const time = new Date(Date.now() + offsetMinutes * 60000);
  return new Date(time.getTime() - time.getTimezoneOffset() * 60000).toISOString().slice(0, 16);
}
