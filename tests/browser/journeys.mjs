import assert from 'node:assert/strict';
import { createHmac } from 'node:crypto';
import {
  readFile, writeFile, rename, unlink,
  mkdir, mkdtemp, rm, stat
} from 'node:fs/promises';
import { spawn } from 'node:child_process';
import { tmpdir, networkInterfaces } from 'node:os';
import { join } from 'node:path';
import { setTimeout as delay } from 'node:timers/promises';
import { chromium } from 'playwright';
import lighthouse from 'lighthouse';

const exchange = '/exchange';
const output = '/evidence/browser';
const phases = [
  'evaluation-restricted',
  'evaluation-scoped',
  'billing',
  'billing-correction',
  'coordinator',
  'recovery-uncertain',
  'security'
];

const recoveryPath = '/api/workspace/recovery';
const casePath = '/cases/DEMO-001/coordinator';
const caseApi = '/api/workspace/cases/DEMO-001';
const coordinatorApi = caseApi + '/coordinator';

let stage = 'startup';

assert.deepEqual(Object.keys(networkInterfaces()), ['lo']);
assert.equal((await stat(exchange)).mode & 0o777, 0o700);

await mkdir(output, { recursive: true });

function otp(secret) {
  const counter = Buffer.alloc(8);
  counter.writeBigUInt64BE(
    BigInt(Math.floor(Date.now() / 30000))
  );

  const key = Buffer.from(secret, 'base64');

  try {
    const mac = createHmac('sha1', key)
      .update(counter).digest();

    return String(
      (mac.readUInt32BE(mac[mac.length - 1] & 15)
        & 0x7fffffff) % 1000000
    ).padStart(6, '0');
  } finally {
    key.fill(0);
  }
}

async function freshOtp(secret) {
  // The existing HTTP fixture may have consumed this window.
  await delay(30000 - Date.now() % 30000 + 1300);
  return otp(secret);
}

async function run(phase, cfg) {
  const origin = cfg.origin;

  assert.match(origin, /^https:\/\/127\.0\.0\.1:\d+$/);

  let browser, context, page, chrome, profile, cdp;

  const denied = [];
  const errors = [];
  const responses = [];
  const checks = [];

  const at = label => {
    stage = `${phase}: ${label}`;
  };

  const pass = label => {
    checks.push(label);
  };

  const visible = async locator => {
    await locator.waitFor({
      state: 'visible',
      timeout: 25000
    });
  };

  const button = name =>
    page.getByRole('button', { name, exact: true });

  async function launch() {
    browser = await chromium.launch({
      headless: true,
      args: [
        '--disable-dev-shm-usage',
        '--disable-background-networking'
      ]
    });

    context = await browser.newContext({
      ignoreHTTPSErrors: true,
      serviceWorkers: 'block',
      timezoneId: 'UTC',
      viewport: { width: 1440, height: 1000 }
    });

    context.on('request', request => {
      const u = new URL(request.url());

      if (u.origin !== origin) {
        denied.push('external-request');
      }
    });

    await context.route('**/*', async route => {
      const u = new URL(route.request().url());

      if (u.origin !== origin) {
        denied.push('blocked-external-request');
        await route.abort();
        return;
      }

      await route.continue();
    });

    context.on('response', response => {
      const u = new URL(response.url());

      if (
        u.origin === origin &&
        u.pathname.startsWith('/api/')
      ) {
        responses.push({
          path: u.pathname,
          status: response.status(),
          noStore: /no-store/i.test(
            response.headers()['cache-control'] ?? ''
          )
        });
      }
    });

    page = await context.newPage();
    page.setDefaultTimeout(25000);

    page.on('pageerror', () => {
      errors.push('pageerror');
    });
  }

  async function login(path) {
    at('password and MFA login');

    await page.goto(origin + path);

    await page.getByLabel(
      'Username', { exact: true }
    ).fill(cfg.username);

    await page.getByLabel(
      'Password', { exact: true }
    ).fill(cfg.password);

    await button('Continue').click();

    await visible(
      page.getByLabel('Verification code')
    );

    await page.getByLabel('Verification code')
      .fill(await freshOtp(cfg.secret));

    await button('Verify and sign in').click();

    await visible(button('Sign out'));
    await visible(
      page.getByText('SYNTHETIC', { exact: true })
    );
    await visible(
      page.getByText('AI OFF', { exact: true })
    );

    const session = await api('/api/auth/session');

    assert.equal(session.aiEnabled, false);
    assert.equal(session.dataMode, 'synthetic');

    pass('actual-password-and-mfa-login');
  }

  // Capture authenticated operational screens only.
  // Password and MFA interactions are never recorded.
  async function recordScreen(name, path, verifyScreen) {
    at(`record authenticated screen: ${name}`);

    const temporary = await mkdtemp(
      join(tmpdir(), 'eisc-m55-recording-')
    );

    const destination = join(output, `${name}.webm`);

    let recordingContext;
    let recordingPage;
    let video;
    let saved = false;

    const outboundBefore = denied.length;
    const errorsBefore = errors.length;

    try {
      const session = await api('/api/auth/session');

      assert.equal(session.dataMode, 'synthetic');
      assert.equal(session.aiEnabled, false);

      recordingContext = await browser.newContext({
        ignoreHTTPSErrors: true,
        serviceWorkers: 'block',
        timezoneId: 'UTC',
        viewport: {
          width: 1440,
          height: 1000
        },
        recordVideo: {
          dir: temporary,
          size: {
            width: 1440,
            height: 1000
          }
        }
      });

      // Copy only the existing authenticated session.
      // Never serialize browser storage or cookies to evidence.
      await recordingContext.addCookies(
        await context.cookies()
      );

      recordingContext.on('request', request => {
        if (new URL(request.url()).origin !== origin) {
          denied.push('recording-external-request');
        }
      });

      await recordingContext.route('**/*', async route => {
        if (
          new URL(route.request().url()).origin !== origin
        ) {
          denied.push('recording-blocked-external-request');
          await route.abort();
          return;
        }

        await route.continue();
      });

      recordingContext.on('response', response => {
        const u = new URL(response.url());

        if (
          u.origin === origin &&
          u.pathname.startsWith('/api/')
        ) {
          responses.push({
            path: u.pathname,
            status: response.status(),
            noStore: /no-store/i.test(
              response.headers()['cache-control'] ?? ''
            )
          });
        }
      });

      recordingPage = await recordingContext.newPage();

      recordingPage.setDefaultTimeout(25000);

      recordingPage.on('pageerror', () => {
        errors.push('recording-pageerror');
      });

      recordingPage.on('websocket', socket => {
        const u = new URL(socket.url());

        if (
          u.host !== new URL(origin).host ||
          u.protocol !== 'wss:'
        ) {
          denied.push('recording-external-websocket');
        }
      });

      video = recordingPage.video();

      assert.ok(video, 'Recording unavailable');

      await recordingPage.goto(origin + path);

      await visible(recordingPage.getByText(
        'SYNTHETIC', { exact: true }
      ));

      await visible(recordingPage.getByText(
        'AI OFF', { exact: true }
      ));

      await verifyScreen(recordingPage);

      assert.equal(
        await recordingPage.getByLabel(
          'Password', { exact: true }
        ).count(),
        0
      );

      // Hold the fully rendered screen for readable evidence.
      await delay(1500);

      // Exercise actual browser refresh, not just API readback.
      await recordingPage.reload();

      await visible(recordingPage.getByRole(
        'button', {
          name: 'Sign out',
          exact: true
        }
      ));

      await visible(recordingPage.getByText(
        'SYNTHETIC', { exact: true }
      ));

      await visible(recordingPage.getByText(
        'AI OFF', { exact: true }
      ));

      await verifyScreen(recordingPage);

      assert.equal(
        new URL(recordingPage.url()).pathname,
        path
      );

      const verifiedSession =
        await recordingContext.request.get(
          origin + '/api/auth/session',
          {
            headers: {
              'X-EISC-Request': 'browser'
            },
            maxRedirects: 0
          }
        );

      assert.equal(verifiedSession.status(), 200);

      assert.match(
        verifiedSession.headers()['cache-control'] ?? '',
        /no-store/i
      );

      const verified = await verifiedSession.json();

      assert.equal(verified.actorId, session.actorId);
      assert.equal(verified.agencyId, session.agencyId);
      assert.equal(verified.dataMode, 'synthetic');
      assert.equal(verified.aiEnabled, false);

      await delay(1500);

      await recordingContext.close();
      recordingContext = undefined;

      assert.equal(denied.length, outboundBefore);
      assert.equal(errors.length, errorsBefore);

      // The recording is exported only after every check passes.
      await video.saveAs(destination);

      assert.ok(
        (await stat(destination)).size > 1024,
        'Empty screen recording'
      );

      saved = true;

      pass(`recorded-screen-and-refresh:${name}`);
    } finally {
      if (recordingContext) {
        await recordingContext.close();
      }

      if (!saved) {
        await rm(destination, {
          force: true
        });
      }

      await rm(temporary, {
        recursive: true,
        force: true,
        maxRetries: 5
      });
    }
  }

  async function screenshot(name) {
    await page.screenshot({
      path: join(output, `${phase}-${name}.png`),
      fullPage: true
    });
  }

  // Authoritative readback only.
  // All operational mutations must originate in the UI.
  async function api(path) {
    assert.ok(path.startsWith('/api/'));

    const response = await context.request.get(
      origin + path,
      {
        headers: {
          'X-EISC-Request': 'browser'
        },
        maxRedirects: 0
      }
    );

    assert.equal(response.status(), 200);

    assert.match(
      response.headers()['cache-control'] ?? '',
      /no-store/i
    );

    return response.json();
  }

  async function pending() {
    return (await api(recoveryPath)).pending;
  }

  async function acknowledge() {
    const acknowledgeButton = button(
      'Acknowledge and return to workspace'
    );

    await visible(acknowledgeButton);

    assert.equal((await pending()).state, 'confirmed');

    await acknowledgeButton.click();

    await page.getByRole('heading', {
      name: 'Submission recovery'
    }).waitFor({ state: 'hidden' });

    assert.equal(await pending(), null);
  }

  async function localTime(selector, offsetMs) {
    const value = new Date(
      Date.now() + offsetMs
    ).toISOString().slice(0, 16);

    await page.locator(selector).fill(value);
  }

  async function logout() {
    at('logout and revoked session');

    await button('Sign out').click();

    await visible(
      page.getByLabel('Username', { exact: true })
    );

    const response = await context.request.get(
      origin + '/api/auth/session',
      {
        headers: {
          'X-EISC-Request': 'browser'
        },
        maxRedirects: 0
      }
    );

    assert.equal(response.status(), 401);

    assert.match(
      response.headers()['cache-control'] ?? '',
      /no-store/i
    );

    pass('logout-session-denied');
  }

  async function lighthouseQueue() {
    at('authenticated Lighthouse audit');

    profile = await mkdtemp(
      join(tmpdir(), 'eisc-m55-')
    );

    chrome = spawn(
      chromium.executablePath(),
      [
        '--headless=new',
        '--no-sandbox',
        '--disable-dev-shm-usage',
        '--disable-background-networking',
        '--disable-component-update',
        '--disable-sync',
        '--no-first-run',
        '--ignore-certificate-errors',
        '--remote-debugging-address=127.0.0.1',
        '--remote-debugging-port=9222',
        `--user-data-dir=${profile}`,
        'about:blank'
      ],
      { stdio: 'ignore' }
    );

    let ready = false;

    for (let i = 0; i < 80; i++) {
      try {
        const response = await fetch(
          'http://127.0.0.1:9222/json/version',
          { signal: AbortSignal.timeout(1000) }
        );

        if (response.ok) {
          ready = true;
          break;
        }
      } catch {}

      await delay(250);
    }

    assert.ok(ready, 'Chrome CDP unavailable');

    cdp = await chromium.connectOverCDP(
      'http://127.0.0.1:9222'
    );

    // Session cookies remain exclusively in ephemeral memory
    // and the temporary isolated Chrome profile.
    await cdp.contexts()[0].addCookies(
      await context.cookies()
    );

    const result = await lighthouse(
      origin + '/queue',
      {
        port: 9222,
        output: 'json',
        logLevel: 'error',
        disableStorageReset: true
      }
    );

    assert.ok(
      result?.lhr && !result.lhr.runtimeError,
      'Lighthouse runtime error'
    );

    const items = result.lhr.audits[
      'network-requests'
    ]?.details?.items;

    assert.ok(
      Array.isArray(items) && items.length > 0,
      'Missing Lighthouse network evidence'
    );

    for (const item of items) {
      const u = new URL(item.url);

      assert.ok(
        u.origin === origin ||
        u.protocol === 'data:' ||
        u.protocol === 'blob:',
        'Lighthouse external request'
      );
    }

    assert.ok(
      items.some(item =>
        new URL(item.url).pathname ===
          '/api/workspace/queue' &&
        item.statusCode === 200
      ),
      'Lighthouse did not reach authenticated queue'
    );

    const summary = {
      categories: Object.fromEntries(
        Object.entries(result.lhr.categories)
          .map(([key, value]) => [key, value.score])
      ),
      requests: items.map(item => ({
        path: ['data:', 'blob:'].includes(
          new URL(item.url).protocol
        ) ? '[local-resource]' :
          new URL(item.url).pathname,
        status: item.statusCode
      })),
      thirdPartyRequests: 0,
      authenticatedQueue: true
    };

    // Do not retain raw Lighthouse reports or cookie material.
    await writeFile(
      join(output, 'lighthouse-summary.json'),
      JSON.stringify(summary, null, 2)
    );

    await cdp.close();
    cdp = undefined;

    chrome.kill('SIGTERM');

    pass('authenticated-lighthouse-zero-third-party');
  }

  async function evaluation() {
    await login('/cases/DEMO-001/evaluation');

    at('health evidence blocker');

    await visible(page.getByText(
      'Missing independently verified signed health evidence.'
    ));

    await visible(
      page.getByText('Assigned to: OSC-001')
    );

    const data = await api(caseApi + '/evaluation');

    assert.equal(data.decision.blocked, true);
    assert.equal(
      data.decision.reason,
      'missing_signed_health_evidence'
    );

    assert.equal(data.verifiedEvidence.length, 0);

    pass('independent-health-evidence-blocker');

    at('consent authorization boundary');

    if (phase === 'evaluation-restricted') {
      await visible(page.getByText(
        'Consent details require a separate authorized assignment.'
      ));

      assert.equal(data.consentAccess, false);
      assert.equal(data.consents.length, 0);
    } else {
      await visible(page.getByRole('heading', {
        name: 'synthetic-service-coordination'
      }));

      assert.equal(data.consentAccess, true);

      const consent = data.consents.find(
        item => item.id === 'CONSENT-SPCH'
      );

      assert.ok(consent);
      assert.equal(consent.serviceId, 'SVC-SPCH-001');
      assert.equal(consent.evidenceBlobId, 'BLOB-CONSENT');
      assert.ok(consent.fields.includes('service-status'));

      await visible(
        page.getByText('Service: SVC-SPCH-001')
      );
    }

    pass('consent-scope-enforced');

    await screenshot('workspace');

    if (phase === 'evaluation-scoped') {
      await recordScreen(
        '03-evaluation-packet',
        '/cases/DEMO-001/evaluation',
        async recordingPage => {
          await visible(recordingPage.getByText(
            'Missing independently verified signed health evidence.'
          ));

          await visible(recordingPage.getByRole(
            'heading', {
              name: 'synthetic-service-coordination'
            }
          ));
        }
      );
    }

    at('cross-case evaluation denial');

    await page.goto(
      origin + '/cases/UNASSIGNED/evaluation'
    );

    await visible(page.getByText(
      'You do not have an active evaluation assignment for this case.'
    ));

    await screenshot('denial');

    pass('cross-case-evaluation-denied');

    await logout();
  }

  async function billing() {
    await login('/queue');

    at('persisted billing queue');

    await visible(page.getByRole('heading', {
      name: 'Billing work queue'
    }));

    await visible(page.getByRole('heading', {
      name: 'M3-ORIGINAL',
      exact: true
    }));

    await screenshot('queue');

    at('T04 authoritative calculation');

    const originalCard = page.locator('article')
      .filter({
        has: page.getByRole('heading', {
          name: 'M3-ORIGINAL',
          exact: true
        })
      });

    await originalCard.getByRole('link', {
      name: 'Review billing line'
    }).click();

    await visible(page.getByRole('heading', {
      name: 'Billing review - M3-ORIGINAL'
    }));

    const original = await api(
      '/api/workspace/billing/lines/M3-ORIGINAL'
    );

    assert.equal(original.line.countedMinutes, 16);
    assert.equal(original.line.units, 2);
    assert.equal(original.line.amount, 38.18);
    assert.equal(original.line.paidAmount, 38.18);

    await visible(page.getByText(/38\.18/).first());

    await screenshot('original');

    pass('T04-persisted-16-minutes-2-units-38.18');

    at('T06 immutable correction lineage');

    await page.goto(
      origin + '/billing/lines/M3-CORRECTION'
    );

    await visible(page.getByRole('heading', {
      name: 'Billing review - M3-CORRECTION'
    }));

    const corrected = await api(
      '/api/workspace/billing/lines/M3-CORRECTION'
    );

    assert.equal(
      corrected.line.previousLineId,
      'M3-ORIGINAL'
    );

    assert.equal(
      corrected.line.state,
      'CorrectionReview'
    );

    assert.equal(corrected.line.correctedAmount, 19.09);
    assert.equal(corrected.line.originalPaidAmount, 38.18);
    assert.equal(corrected.line.paidDifference, 19.09);

    await visible(page.getByText(/19\.09/).first());
    await screenshot('correction');

    pass('T06-original-paid-record-and-lineage');

    await recordScreen(
      '04-billing-correction',
      '/billing/lines/M3-CORRECTION',
      async recordingPage => {
        await visible(recordingPage.getByRole(
          'heading', {
            name: 'Billing review - M3-CORRECTION'
          }
        ));

        await visible(
          recordingPage.getByText(/19\.09/).first()
        );
      }
    );

    at('T05 persisted financial hold');

    await page.goto(
      origin + '/billing/lines/M3-BALANCE-LINE'
    );

    await visible(page.getByRole('heading', {
      name: 'Billing review - M3-BALANCE-LINE'
    }));

    const held = await api(
      '/api/workspace/billing/lines/M3-BALANCE-LINE'
    );

    assert.equal(held.line.state, 'Held');

    assert.ok(held.line.holdReasons.includes(
      'authorization_balance_insufficient'
    ));

    await visible(
      page.getByText(/held|hold/i).first()
    );

    await screenshot('hold');

    pass('T05-financial-hold-preserved');

    at('unassigned billing denial');

    await page.goto(
      origin + '/billing/lines/UNASSIGNED'
    );

    await visible(page.getByText(
      'Billing line unavailable or assignment not authorized.'
    ));

    await screenshot('denial');

    pass('unauthorized-billing-line-denied');

    await logout();
  }

  async function billingCorrection() {
    await login('/queue');

    at('independent paid-line browser fixture');

    const originalId = 'Q2B-ORIGINAL';
    const billingApi = '/api/workspace/billing/lines';

    await visible(page.getByRole('heading', {
      name: originalId,
      exact: true
    }));

    const before = await api(billingApi);
    const originalBefore = await api(
      `${billingApi}/${originalId}`
    );

    assert.equal(originalBefore.line.state, 'Reconciled');
    assert.equal(originalBefore.line.paidAmount, 38.18);
    assert.equal(originalBefore.line.paymentCount, 1);

    const card = page.locator('article').filter({
      has: page.getByRole('heading', {
        name: originalId,
        exact: true
      })
    });

    await card.getByRole('link', {
      name: 'Review billing line'
    }).click();

    await visible(page.getByRole('heading', {
      name: 'Billing review - Q2B-ORIGINAL'
    }));

    at('required signed correction evidence');

    await page.getByLabel('Action')
      .selectOption('correct');

    const correctionButton = button(
      'Record signed correction'
    );

    await visible(correctionButton);

    assert.equal(
      await correctionButton.isDisabled(),
      true
    );

    await visible(page.getByText(
      'Applicable evidence must be selected.'
    ));

    await page.getByLabel('Registered evidence')
      .selectOption('Q2B-SIGNED-CORRECTION');

    assert.equal(
      await correctionButton.isEnabled(),
      true
    );

    await screenshot('signed-evidence-selected');

    pass('browser-correction-requires-signed-evidence');

    at('actual browser financial correction submission');

    assert.equal(await pending(), null);

    // The production browser generates its own request key
    // and correction identity. Do not rewrite either.
    await correctionButton.click();

    await visible(button(
      'Acknowledge and return to workspace'
    ));

    assert.equal(
      (await pending()).state,
      'confirmed'
    );

    await screenshot('correction-confirmed');

    await acknowledge();

    const after = await api(billingApi);

    const previousIds = new Set(
      before.lines.map(line => line.lineId)
    );

    const newLines = after.lines.filter(
      line => !previousIds.has(line.lineId)
    );

    assert.equal(newLines.length, 1);

    const newId = newLines[0].lineId;

    assert.match(
      newId,
      /^correction-[0-9a-f-]{36}$/i
    );

    at('navigate to recorded correction');

    await page.getByRole('link', {
      name: 'Back to work queue'
    }).click();

    const newCard = page.locator('article').filter({
      has: page.getByRole('heading', {
        name: newId,
        exact: true
      })
    });

    await visible(newCard);

    await newCard.getByRole('link', {
      name: 'Review billing line'
    }).click();

    await visible(page.getByRole('heading', {
      name: `Billing review - ${newId}`
    }));

    const correction = await api(
      `${billingApi}/${newId}`
    );

    assert.equal(
      correction.line.previousLineId,
      originalId
    );

    assert.equal(
      correction.line.state,
      'CorrectionReview'
    );

    assert.equal(correction.line.countedMinutes, 9);
    assert.equal(correction.line.units, 1);
    assert.equal(correction.line.correctedAmount, 19.09);
    assert.equal(correction.line.originalPaidAmount, 38.18);
    assert.equal(correction.line.paidDifference, 19.09);
    assert.equal(correction.line.paidAmount, 0);
    assert.equal(correction.line.paymentCount, 0);
    assert.equal(correction.line.submissionId, null);

    await visible(page.getByText(/19\.09/).first());

    await screenshot('new-correction');

    pass('actual-browser-created-correction');
    pass('browser-correction-review-financial-invariants');

    at('original financial record preservation');

    const originalAfter = await api(
      `${billingApi}/${originalId}`
    );

    assert.deepEqual(
      originalAfter.line,
      originalBefore.line
    );

    const retainedM3 = await api(
      `${billingApi}/M3-CORRECTION`
    );

    assert.equal(
      retainedM3.line.previousLineId,
      'M3-ORIGINAL'
    );

    await page.goto(
      `${origin}/billing/lines/${originalId}`
    );

    await visible(page.getByRole('heading', {
      name: 'Billing review - Q2B-ORIGINAL'
    }));

    await visible(page.getByText(/38\.18/).first());

    await screenshot('original-paid-preserved');

    pass('original-paid-record-immutable');
    pass('existing-M3-correction-preserved');

    await logout();
  }

  async function fixtureCheckpoint(action) {
    assert.equal(phase, 'security');

    assert.ok([
      'revoke-assignment',
      'expire-session'
    ].includes(action));

    const step = join(exchange, `${phase}.step`);
    const ready = join(exchange, `${phase}.ready`);

    await writeFile(
      step + '.tmp',
      action,
      { mode: 0o600, flag: 'wx' }
    );

    await rename(step + '.tmp', step);

    for (let i = 0; i < 240; i++) {
      try {
        const result = (
          await readFile(ready, 'utf8')
        ).trim();

        assert.equal(result, action);

        await unlink(ready);
        return;
      } catch (error) {
        if (error.code !== 'ENOENT') throw error;
      }

      await delay(250);
    }

    throw new Error('Synthetic fixture checkpoint timed out');
  }

  async function uncertainRecovery() {
    await login(casePath);

    at('unresolved recovery blocks new work');

    const entry = await pending();

    assert.equal(entry.state, 'attempted');
    assert.equal(
      entry.requestKey,
      'M5-RECOVERY-UNCERTAIN'
    );

    await visible(page.getByRole('heading', {
      name: 'Submission recovery'
    }));

    await visible(button('Retry identical submission'));

    await visible(page.getByText(
      'The outcome is unresolved. Retry the original request. Do not create a replacement submission.'
    ));

    assert.equal(
      await button('Document contact').isVisible(),
      false
    );

    assert.equal(
      await button(
        'Acknowledge and return to workspace'
      ).count(),
      0
    );

    await screenshot('unresolved-blocking');

    pass('unresolved-recovery-blocks-replacement-work');

    at('real sign-out retains unresolved submission');

    await logout();

    await login(casePath);

    await visible(button('Retry identical submission'));

    const resumed = await pending();

    assert.equal(
      resumed.requestKey,
      entry.requestKey
    );

    assert.equal(resumed.state, 'attempted');

    pass('unresolved-recovery-survives-signout');

    at('real rejected retry remains unresolved');

    const execution = page.waitForResponse(
      response =>
        new URL(response.url()).pathname ===
          recoveryPath + '/execute' &&
        response.request().method() === 'POST'
    );

    await button('Retry identical submission').click();

    const rejected = await execution;

    assert.equal(rejected.status(), 400);

    await visible(button('Retry identical submission'));

    const retained = await pending();

    assert.equal(retained.state, 'attempted');

    assert.equal(
      retained.requestKey,
      entry.requestKey
    );

    assert.equal(
      await button(
        'Acknowledge and return to workspace'
      ).count(),
      0
    );

    assert.equal(
      await button('Document contact').isVisible(),
      false
    );

    await screenshot('rejected-retry-unresolved');

    pass('rejected-retry-does-not-settle-uncertain-work');

    await logout();
  }

  async function security() {
    const evaluationPath =
      '/cases/DEMO-001/evaluation';

    await login(evaluationPath);

    at('authorized evaluator workspace');

    await visible(page.getByRole('heading', {
      name: 'Evaluation - DEMO-001'
    }));

    const original = await api(
      caseApi + '/evaluation'
    );

    assert.equal(original.consentAccess, true);

    pass('authorized-evaluator-before-revocation');

    at('unauthorized role deep links');

    await page.goto(origin + casePath);

    await visible(page.getByText(
      'You do not have access to this case.'
    ));

    await page.goto(
      origin + '/billing/lines/M3-ORIGINAL'
    );

    await visible(page.getByText(
      'Billing line unavailable or assignment not authorized.'
    ));

    pass('actual-browser-unauthorized-role-denied');

    await page.goto(origin + evaluationPath);

    await visible(page.getByRole('heading', {
      name: 'Evaluation - DEMO-001'
    }));

    at('revoke live evaluator assignment');

    await fixtureCheckpoint('revoke-assignment');

    // Existing authenticated browser, same page, actual
    // application refresh against the changed assignment.
    await button('Refresh').click();

    await visible(page.getByText(
      'You do not have an active evaluation assignment for this case.'
    ));

    assert.equal(
      await page.getByRole('heading', {
        name: 'Consent purpose and scope'
      }).count(),
      0
    );

    assert.equal(
      await page.getByRole('heading', {
        name: 'Independently verified evidence'
      }).count(),
      0
    );

    const deniedResponse = await context.request.get(
      origin + caseApi + '/evaluation',
      {
        headers: {
          'X-EISC-Request': 'browser'
        },
        maxRedirects: 0
      }
    );

    assert.equal(deniedResponse.status(), 403);

    assert.equal(
      (await api('/api/auth/session')).actorId,
      'M5-EVALUATOR'
    );

    await screenshot('assignment-revoked');

    pass('live-assignment-revocation-removes-data');
    pass('consent-scope-does-not-restore-evaluation-access');

    at('expire active authenticated browser session');

    await fixtureCheckpoint('expire-session');

    const expiredResponse = page.waitForResponse(
      response =>
        new URL(response.url()).pathname ===
          caseApi + '/evaluation' &&
        response.status() === 401
    );

    await button('Refresh').click();

    const expired = await expiredResponse;

    assert.match(
      expired.headers()['cache-control'] ?? '',
      /no-store/i
    );

    await visible(page.getByLabel(
      'Username', { exact: true }
    ));

    assert.equal(
      await button('Sign out').count(),
      0
    );

    const expiredSession = await context.request.get(
      origin + '/api/auth/session',
      {
        headers: {
          'X-EISC-Request': 'browser'
        },
        maxRedirects: 0
      }
    );

    assert.equal(expiredSession.status(), 401);

    await page.goto(origin + evaluationPath);

    await visible(page.getByLabel(
      'Username', { exact: true }
    ));

    assert.equal(
      await page.getByRole('heading', {
        name: 'Consent purpose and scope'
      }).count(),
      0
    );

    await screenshot('session-expired');

    pass('actual-session-idle-expiration');
    pass('expired-session-protected-deep-link-denied');
  }

  async function reviewTask(taskId) {
    const snapshot = await api(coordinatorApi);

    const outstanding = snapshot.history.tasks
      .filter(task => task.status !== 'closed');

    const index = outstanding.findIndex(
      task => task.id === taskId
    );

    assert.ok(index >= 0);
    assert.equal(outstanding[index].status, 'open');
    assert.equal(
      outstanding[index].kind,
      'coordinator_followup'
    );

    const rows = page.locator('.commitment-row:visible');

    await visible(rows.nth(index));

    const row = rows.nth(index);

    await visible(row.getByRole('button', {
      name: 'Review task',
      exact: true
    }));

    await row.getByRole('button', {
      name: 'Review task',
      exact: true
    }).click();
  }

  async function coordinator() {
    await login('/queue');

    at('assigned coordinator queue');

    const caseLink = () =>
      page.locator('a.case-row')
        .filter({ hasText: 'DEMO-001' });

    await visible(caseLink());

    await screenshot('queue');

    await recordScreen(
      '01-work-queue',
      '/queue',
      async recordingPage => {
        await visible(
          recordingPage.locator('a.case-row')
            .filter({ hasText: 'DEMO-001' })
        );
      }
    );

    await lighthouseQueue();

    at('real case navigation');

    await caseLink().click();

    await visible(page.getByRole('heading', {
      name: 'Maya Example'
    }));

    const speech = page.locator('.service-card')
      .filter({ hasText: 'SVC-SPCH-001' });

    const special = page.locator('.service-card')
      .filter({ hasText: 'SVC-SI-001' });

    await visible(speech.getByText(
      'First visit not confirmed'
    ));

    await visible(special.getByText(
      /First visit confirmed:/
    ));

    await screenshot('coordinator');

    pass('actual-queue-case-independent-service-state');

    await recordScreen(
      '02-next-call',
      casePath,
      async recordingPage => {
        await visible(recordingPage.getByRole(
          'heading', {
            name: 'Maya Example'
          }
        ));

        const recordedSpeech = recordingPage
          .locator('.service-card')
          .filter({ hasText: 'SVC-SPCH-001' });

        const recordedSpecial = recordingPage
          .locator('.service-card')
          .filter({ hasText: 'SVC-SI-001' });

        await visible(recordedSpeech.getByText(
          'First visit not confirmed'
        ));

        await visible(recordedSpecial.getByText(
          /First visit confirmed:/
        ));
      }
    );

    at('prepare real browser contact');

    assert.equal(await pending(), null);

    const baseline = await api(coordinatorApi);

    const fact = 'Q2 synthetic browser contact';
    const commitment = 'Q2 synthetic browser follow-up';
    const evidenceText = 'Q2 synthetic completion evidence';

    await button('Document contact').click();

    await localTime('#activity-time', -600000);
    await localTime('#activity-start', -600000);
    await localTime('#activity-end', -300000);

    await page.locator('#fact-0').fill(fact);
    await page.locator('#commitment').fill(commitment);

    await localTime('#commitment-due', 86400000);

    // Permit preparation, but interrupt the first execution
    // before the request reaches the server.
    await page.route(
      origin + recoveryPath + '/execute',
      route => route.abort()
    );

    await button('Save confirmed contact').click();

    await visible(button('Execute saved submission'));

    const prepared = await pending();

    assert.equal(prepared.state, 'prepared');
    assert.ok(prepared.requestKey);

    const untouched = await api(coordinatorApi);

    assert.equal(
      untouched.history.events.length,
      baseline.history.events.length
    );

    assert.equal(
      untouched.history.tasks.length,
      baseline.history.tasks.length
    );

    await screenshot('prepared');

    pass('prepared-submission-no-business-effect');

    at('actual browser process restart');

    await browser.close();

    assert.equal(browser.isConnected(), false);

    browser = undefined;
    context = undefined;
    page = undefined;

    // New Chromium process and clean browser context.
    await launch();

    await login(casePath);

    await visible(button('Execute saved submission'));

    const recovered = await pending();

    assert.equal(recovered.state, 'prepared');

    assert.equal(
      recovered.requestKey,
      prepared.requestKey
    );

    pass('browser-process-restart-fresh-authentication');

    at('discard committed execution response');

    let committed = false;
    let deliveries = 0;

    await page.route(
      origin + recoveryPath + '/execute',
      async route => {
        deliveries++;

        const response = await route.fetch({
          maxRedirects: 0,
          maxRetries: 0
        });

        committed = response.status() === 200;

        // The real server executed the write.
        // The browser must never receive its response.
        await route.abort();
      }
    );

    await button('Execute saved submission').click();

    await visible(button(
      'Acknowledge and return to workspace'
    ));

    assert.equal(deliveries, 1);
    assert.equal(committed, true);

    const settled = await pending();

    assert.equal(settled.state, 'confirmed');

    assert.equal(
      settled.requestKey,
      prepared.requestKey
    );

    await screenshot('confirmed-after-loss');

    await page.unroute(
      origin + recoveryPath + '/execute'
    );

    await acknowledge();

    await visible(page.getByText(fact).first());

    const now = await api(coordinatorApi);

    const events = now.history.events.filter(event =>
      event.confirmedFacts.some(
        item => item.text === fact
      )
    );

    assert.equal(events.length, 1);

    const event = events[0];

    const task = now.history.tasks.find(
      item => item.id === 'followup-' + event.id
    );

    assert.ok(task);
    assert.equal(task.status, 'open');
    assert.equal(task.ownerId, 'OSC-001');

    assert.equal(
      now.history.events.length,
      baseline.history.events.length + 1
    );

    assert.equal(
      now.history.tasks.length,
      baseline.history.tasks.length + 1
    );

    pass('discarded-response-durable-confirmed-recovery');
    pass('atomic-contact-and-followup-exactly-once');

    at('record task completion evidence');

    await reviewTask(task.id);

    await page.locator('#completion-text')
      .fill(evidenceText);

    await localTime('#completion-time', -120000);

    await button('Save completion evidence').click();

    await acknowledge();

    await visible(
      page.getByText(evidenceText).first()
    );

    const evidenced = await api(coordinatorApi);

    const evidence = evidenced.history.events.find(
      item => item.confirmedFacts.some(fact =>
        fact.id === task.id &&
        fact.text === evidenceText
      )
    );

    assert.ok(evidence);

    const stillOpen = evidenced.history.tasks.find(
      item => item.id === task.id
    );

    assert.equal(stillOpen.status, 'open');
    assert.equal(stillOpen.closingEvidenceEventId, null);

    await screenshot('completion-evidence');

    pass('completion-evidence-does-not-close-task');

    at('explicit task closure');

    await reviewTask(task.id);

    await visible(page.locator('#closing-evidence'));

    await page.locator('#closing-evidence')
      .selectOption(evidence.id);

    await button(
      'Close task with selected evidence'
    ).click();

    await acknowledge();

    const final = await api(coordinatorApi);

    const closed = final.history.tasks.find(
      item => item.id === task.id
    );

    assert.equal(closed.status, 'closed');

    assert.equal(
      closed.closingEvidenceEventId,
      evidence.id
    );

    assert.equal(
      final.history.events.length,
      baseline.history.events.length + 2
    );

    assert.equal(
      final.history.tasks.length,
      baseline.history.tasks.length + 1
    );

    await screenshot('task-closed');

    pass('explicit-evidence-backed-task-closure');

    at('protected AI-OFF deep link');

    await page.goto(
      origin + '/cases/DEMO-001/ai/drafts/NONEXISTENT'
    );

    const draft = await api(
      caseApi + '/ai/drafts/NONEXISTENT'
    );

    assert.equal(draft.aiEnabled, false);
    assert.equal(draft.draftAvailable, false);
    assert.equal(draft.reason, 'ai_disabled');

    await visible(
      page.getByText(/AI is disabled|AI remains off|AI OFF/i)
        .first()
    );

    await screenshot('drafting-off');

    pass('protected-draft-deep-link-ai-off');

    at('cross-case coordinator denial');

    await page.goto(
      origin + '/cases/UNASSIGNED/coordinator'
    );

    await visible(page.getByText(
      'You do not have access to this case.'
    ));

    await screenshot('denial');

    pass('cross-case-coordinator-denied');

    await logout();
  }

  try {
    await launch();

    if (phase.startsWith('evaluation')) {
      await evaluation();
    } else if (phase === 'billing') {
      await billing();
    } else if (phase === 'billing-correction') {
      await billingCorrection();
    } else if (phase === 'coordinator') {
      await coordinator();
    } else if (phase === 'recovery-uncertain') {
      await uncertainRecovery();
    } else if (phase === 'security') {
      await security();
    } else {
      throw new Error('Unknown phase');
    }

    at('browser security and evidence verification');

    assert.equal(denied.length, 0);
    assert.equal(errors.length, 0);

    const sensitiveReads = responses.filter(response =>
      response.status === 200 &&
      (
        response.path === '/api/auth/session' ||
        response.path.startsWith('/api/workspace/')
      )
    );

    assert.ok(sensitiveReads.length > 0);

    assert.ok(sensitiveReads.every(
      response => response.noStore
    ));

    pass('sensitive-responses-no-store');
    pass('zero-outbound-browser-requests');
    pass('zero-browser-page-errors');

    await writeFile(
      join(output, `${phase}-result.json`),
      JSON.stringify({
        phase,
        passed: true,
        checks,
        responses,
        externalRequests: denied.length,
        pageErrors: errors.length
      }, null, 2)
    );
  } finally {
    if (cdp) {
      await cdp.close().catch(() => {});
    }

    if (chrome && chrome.exitCode === null) {
      chrome.kill('SIGTERM');

      for (
        let i = 0;
        i < 30 && chrome.exitCode === null;
        i++
      ) {
        await delay(100);
      }

      if (chrome.exitCode === null) {
        chrome.kill('SIGKILL');
      }
    }

    if (profile) {
      await rm(profile, {
        recursive: true,
        force: true,
        maxRetries: 5
      });
    }

    if (browser) {
      await browser.close();
    }
  }
}

for (const phase of phases) {
  stage = `${phase}: fixture request`;

  const request = join(exchange, `${phase}.json`);
  const result = join(exchange, `${phase}.done`);

  let raw;
  let cfg;

  try {
    for (let i = 0; i < 2400; i++) {
      try {
        const info = await stat(request);

        assert.equal(info.mode & 0o777, 0o600);

        raw = await readFile(request);
        break;
      } catch (error) {
        if (error.code !== 'ENOENT') throw error;
        await delay(250);
      }
    }

    assert.ok(raw, 'Fixture request timed out');

    cfg = JSON.parse(raw.toString('utf8'));

    raw.fill(0);
    raw = undefined;

    await unlink(request);

    await run(phase, cfg);

    await writeFile(
      result + '.tmp',
      'PASS\n',
      { mode: 0o600, flag: 'wx' }
    );

    await rename(result + '.tmp', result);

    console.log(`PASS: ${phase}`);
  } catch (error) {
    // Do not log Playwright call logs, request bodies,
    // cookies, credentials, OTPs or raw exception messages.
    const diagnostic =
      `FAIL: ${stage} (${error?.name ?? 'Error'})`;

    await writeFile(
      result + '.tmp',
      diagnostic + '\n',
      { mode: 0o600, flag: 'wx' }
    );

    await rename(result + '.tmp', result);

    console.error(diagnostic);

    process.exitCode = 1;
    break;
  } finally {
    if (raw) raw.fill(0);

    if (cfg) {
      cfg.password = '';
      cfg.secret = '';
    }
  }
}
