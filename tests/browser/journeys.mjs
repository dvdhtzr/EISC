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

const exchange = process.platform === 'win32'
  ? join(tmpdir(), 'eisc-browser-exchange')
  : '/exchange';
const output = process.platform === 'win32'
  ? join(tmpdir(), 'eisc-browser-evidence')
  : '/evidence/browser';
const packetPhases = [
  'packet-pending',
  'packet-rejected',
  'packet-corrected',
  'packet-consent-restricted',
  'packet-consent-scoped'
];

const intakePhases = [
  'intake-reconciliation-held', 'intake-reconciliation-rejected',
  'intake-reconciliation-verified', 'intake-reconciliation-successor',
  'intake-reconciliation-revoked', 'intake-combined-contact',
  'intake-combined-appointment', 'intake-combined-correction'
];

const exceptionPhases = [
  'exception-rejected','exception-verified','exception-source-hold',
  'exception-submit','exception-revoked'
];

const ordinaryPhases = [
  'evaluation-restricted',
  'evaluation-scoped',
  'evaluation-verified',
  'billing',
  'billing-correction',
  'billing-duration-correction',
  'coordinator',
  'papone-signing',
  'recovery-uncertain',
  'security',
  'emergency-admin',
  'emergency-recipient',
  'emergency-revoke',
  ...packetPhases
];

const runnerArgs = process.argv.slice(2);

assert.ok(
  runnerArgs.length === 0 ||
  (runnerArgs.length === 1 &&
    ['--packet-browser-only', '--intake-browser-only', '--referral-exception-browser-only', '--temporary-coverage-browser-only'].includes(runnerArgs[0]))
);

const phases = runnerArgs[0] === '--temporary-coverage-browser-only'
  ? ['temporary-coverage', 'primary-handoff', 'supervision'] : runnerArgs[0] === '--referral-exception-browser-only'
  ? [...intakePhases, ...exceptionPhases] : runnerArgs[0] === '--intake-browser-only'
  ? intakePhases : runnerArgs[0] === '--packet-browser-only'
    ? packetPhases : ordinaryPhases;

const recoveryPath = '/api/workspace/recovery';
const casePath = '/cases/DEMO-001/coordinator';
const caseApi = '/api/workspace/cases/DEMO-001';
const coordinatorApi = caseApi + '/coordinator';

let stage = 'startup';

const interfaces = networkInterfaces();
if (process.platform === 'win32') {
  const loopback = Object.entries(interfaces)
    .filter(([name]) => /loopback/i.test(name))
    .flatMap(([, entries]) => entries ?? []);

  assert.ok(
    loopback.length > 0 && loopback.every(entry => entry.internal === true),
    'Windows browser qualification requires an internal loopback interface'
  );
} else {
  assert.deepEqual(Object.keys(interfaces), ['lo']);
}
if (process.platform === 'win32') {
  await mkdir(exchange, { recursive: true, mode: 0o700 });
  assert.ok((await stat(exchange)).isDirectory());
} else {
  assert.equal((await stat(exchange)).mode & 0o777, 0o700);
}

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

  async function packetDocuments() {
    const path = '/cases/Q43-PACKET-CASE/evaluation';
    const endpoint =
      '/api/workspace/cases/Q43-PACKET-CASE/evaluation';

    await login(path);

    at('persisted packet document history');

    await visible(page.getByRole('heading', {
      name: 'Evaluation - Q43-PACKET-CASE',
      exact: true
    }));

    await visible(page.getByRole('heading', {
      name: 'Document collection and review history'
    }));

    const data = await api(endpoint);
    const session = await api('/api/auth/session');

    assert.equal(session.agencyId, 'AGY-A');
    assert.equal(data.caseId, 'Q43-PACKET-CASE');
    assert.equal(data.referralDate, '2026-09-01');
    assert.equal(data.packetReviewRequired, true);
    assert.equal(data.submissionAuthorized, false);
    assert.equal(data.baseItemsVerified, false);

    await visible(page.getByText(
      /Release on hold\. Verification of checklist items/
    ));

    const consentScoped =
      phase === 'packet-consent-scoped';

    assert.equal(data.consentAccess, consentScoped);

    const health = data.packetChecklist.find(
      item => item.id === '04'
    );

    const documents = data.packetHistory;
    const healthHistory = documents.filter(
      item => item.kind === 'signed_health_evidence'
    );
    const consentHistory = documents.filter(
      item => item.kind ===
        'mde_signed_evaluation_consent'
    );

    const fields = [
      'id', 'kind', 'blobId', 'previousId',
      'submittedBy', 'receivedAt', 'reviewerId',
      'reviewedAt', 'decision', 'reason', 'superseded'
    ].sort();

    assert.equal(
      new Set(documents.map(item => item.id)).size,
      documents.length
    );

    for (const item of documents) {
      assert.deepEqual(Object.keys(item).sort(), fields);
      assert.match(item.id, /^[a-f0-9]{32}$/);
    }

    const serialized = JSON.stringify(data);

    assert.ok(!serialized.includes(cfg.password));
    assert.ok(!serialized.includes(cfg.secret));

    const current = healthHistory.filter(
      item => !item.superseded
    );

    assert.equal(current.length, 1);

    async function showDocument(item, status) {
      const card = page.locator(
        `[data-document-id="${item.id}"]`
      );

      await visible(card);

      await visible(card.getByText(status, {
        exact: true
      }));

      await visible(card.getByText(
        `Submitted by: ${item.submittedBy}`,
        { exact: true }
      ));

      if (item.previousId) {
        await visible(card.getByText(
          `Replaces: ${item.previousId}`,
          { exact: true }
        ));
      }

      await card.getByText(
        'Document and review provenance',
        { exact: true }
      ).click();

      await visible(card.getByText(
        `Source reference: ${item.blobId}`,
        { exact: true }
      ));

      if (item.decision) {
        assert.equal(
          item.reviewerId, 'Q43-PACKET-REVIEW'
        );

        assert.ok(Number.isFinite(
          Date.parse(item.reviewedAt)
        ));

        await visible(card.getByText(
          `Reviewed by: ${item.reviewerId}`,
          { exact: true }
        ));

        await visible(card.getByText(
          `Recorded decision: ${item.decision}`,
          { exact: true }
        ));

        await visible(card.getByText(
          `Review finding: ${item.reason}`,
          { exact: true }
        ));
      } else {
        assert.equal(item.reviewerId, null);
        assert.equal(item.reason, null);

        assert.equal(await card.getByText(
          /^Reviewed by:/
        ).count(), 0);
      }

      if (item.superseded) {
        await visible(card.getByText(
          /Original source and review retained for history/
        ));
      }
    }

    const blocked =
      phase === 'packet-pending' ||
      phase === 'packet-rejected';

    assert.equal(data.decision.blocked, blocked);
    assert.equal(
      health.status,
      blocked ? 'not_verified' : 'verified'
    );

    if (blocked) {
      assert.equal(healthHistory.length, 1);
      assert.equal(health.sourceBlobIds.length, 0);

      await visible(page.getByText(
        'Missing independently verified signed health evidence.'
      ));

      const original = current[0];

      assert.equal(original.previousId, null);

      if (phase === 'packet-pending') {
        assert.equal(original.decision, null);

        await showDocument(
          original, 'Pending independent review'
        );
      } else {
        assert.equal(original.decision, 'rejected');
        assert.equal(
          original.reason, 'Synthetic signature missing'
        );

        await showDocument(
          original, 'Rejected - correction required'
        );
      }
    } else {
      assert.equal(
        healthHistory.length,
        phase === 'packet-corrected' ? 2 : 3
      );

      const original = healthHistory.find(
        item => item.previousId === null
      );

      assert.ok(original);
      assert.equal(original.superseded, true);
      assert.equal(original.decision, 'rejected');
      assert.equal(
        original.reason, 'Synthetic signature missing'
      );

      const correction = healthHistory.find(
        item => item.previousId === original.id
      );

      assert.ok(correction);
      assert.equal(correction.decision, 'verified');
      assert.equal(
        correction.reason,
        'Synthetic corrected document reviewed'
      );

      await showDocument(original, 'Superseded');

      await showDocument(
        correction,
        correction.superseded
          ? 'Superseded'
          : 'Independently verified'
      );

      if (phase !== 'packet-corrected') {
        const replacement = current[0];

        assert.equal(
          replacement.previousId, correction.id
        );

        assert.equal(replacement.decision, 'verified');
        assert.equal(correction.superseded, true);

        await showDocument(
          replacement, 'Independently verified'
        );
      }

      assert.deepEqual(
        health.sourceBlobIds, [current[0].blobId]
      );

      await visible(page.getByText(
        'Health evidence requirement satisfied',
        { exact: true }
      ));
    }

    at('separate consent disclosure scope');

    const consentItem = data.packetChecklist.find(
      item => item.id === '02'
    );

    if (consentScoped) {
      assert.equal(consentHistory.length, 1);
      assert.equal(consentItem.status, 'not_verified');

      await showDocument(
        consentHistory[0],
        'Pending independent review'
      );

      assert.equal(await page.getByText(
        'Consent details require a separate authorized assignment.'
      ).count(), 0);
    } else {
      assert.equal(consentHistory.length, 0);
      assert.equal(consentItem.status, 'restricted');
      assert.equal(consentItem.sourceBlobIds.length, 0);
      assert.equal(data.consents.length, 0);

      await visible(page.getByText(
        'Consent details require a separate authorized assignment.'
      ));
    }

    assert.equal(
      await page.locator('[data-document-id]').count(),
      documents.length
    );

    pass('exact-persisted-document-history');
    pass('independent-review-provenance');
    pass('separate-consent-disclosure-scope');
    pass('document-collection-does-not-authorize-release');
    pass('closed-document-projection');

    await screenshot('document-history');

    at('cross-case document history denial');

    const deniedResponse = await context.request.get(
      origin + caseApi + '/evaluation',
      {
        headers: { 'X-EISC-Request': 'browser' },
        maxRedirects: 0
      }
    );

    assert.equal(deniedResponse.status(), 403);

    await page.goto(
      origin + '/cases/DEMO-001/evaluation'
    );

    await visible(page.getByText(
      'You do not have an active evaluation assignment for this case.'
    ));

    assert.equal(
      await page.locator('[data-document-id]').count(), 0
    );

    pass('cross-case-document-history-denied');

    await logout();
  }

  async function evaluation() {
    await login('/cases/DEMO-001/evaluation');

    if (phase === 'evaluation-verified') {
      at('independently verified evaluation checklist');

      const data = await api(caseApi + '/evaluation');

      assert.equal(data.packetChecklist.length, 6);
      assert.equal(data.baseItemsVerified, true);
      assert.equal(data.conditionalItems.length, 4);
      assert.equal(data.conditionalRequirementsResolved, false);
      assert.equal(data.packetReadyForReview, false);

      for (const item of data.conditionalItems) {
        assert.equal(item.status, 'applicability_unknown');

        const conditionalCard = page.locator(
          `[data-conditional-item="${item.id}"]`
        );

        await visible(conditionalCard.getByText(
          'Applicability undetermined',
          { exact: true }
        ));
      }

      pass('conditional-applicability-remains-unresolved');
      assert.equal(data.decision.blocked, false);
      assert.equal(data.packetReviewRequired, true);
      assert.equal(data.submissionAuthorized, false);
      assert.equal(data.referralDate, '2026-09-01');
      assert.equal(data.packetDeadline.due, '2026-09-30');

      for (const item of data.packetChecklist) {
        assert.equal(item.status, 'verified');
        assert.equal(item.sourceBlobIds.length, 1);

        const card = page.locator(
          `[data-checklist-item="${item.id}"]`
        );

        await visible(card.getByText(
          'Verified evidence registered',
          { exact: true }
        ));
      }

      const health = page.locator(
        '[data-checklist-item="04"]'
      );

      await health.getByText(
        'Registered source references',
        { exact: true }
      ).click();

      await visible(health.getByText(
        'M5-HEALTH-FIXTURE',
        { exact: true }
      ));

      await visible(page.getByText(
        'Packet deadline: 2026-09-30',
        { exact: true }
      ));

      await visible(page.getByText(
        'Health evidence requirement satisfied',
        { exact: true }
      ));

      await visible(page.getByText(
        'All six base items independently registered; packet review required.',
        { exact: true }
      ));

      const followup = data.followups.find(
        task => task.id === 'TASK-HEALTH'
      );

      assert.ok(followup);
      assert.equal(followup.status, 'open');
      assert.equal(followup.ownerId, 'OSC-001');

      await screenshot('verified-checklist');

      pass('six-independent-base-checklist-items');
      pass('original-referral-deadline-preserved');
      pass('health-source-provenance-visible');
      pass('verification-does-not-authorize-submission');
      pass('verification-does-not-close-followup');

      assert.equal(data.responsibility.hasOpenTask, true);
      assert.equal(data.responsibility.canComplete, true);
      assert.equal(data.responsibility.completion, null);

      at('explicit evidence-backed follow-up completion');

      await visible(button('Complete health-evidence follow-up'));
      await button('Complete health-evidence follow-up').click();

      await visible(button('Acknowledge and return to workspace'));

      const completionPending = await pending();

      assert.equal(completionPending.state, 'confirmed');
      assert.equal(completionPending.expectedVersion, '1');
      assert.equal(
        completionPending.path,
        caseApi + '/evaluation/complete'
      );

      await page.reload();

      assert.equal(
        (await pending()).requestKey,
        completionPending.requestKey
      );

      await acknowledge();

      await visible(page.getByText(
        'Health-evidence follow-up completed.',
        { exact: true }
      ));

      const completed = await api(caseApi + '/evaluation');

      assert.equal(completed.responsibility.hasOpenTask, false);
      assert.equal(completed.responsibility.canComplete, false);
      assert.equal(
        completed.responsibility.completion.ownerId,
        'M5-EVALUATOR'
      );
      assert.equal(
        completed.responsibility.completion.sourceBlobId,
        'M5-HEALTH-FIXTURE'
      );

      assert.equal(completed.submissionAuthorized, false);

      await screenshot('evaluation-followup-completed');

      pass('explicit-evidence-backed-evaluation-completion');
      pass('evaluation-completion-recovery');

      await logout();
      return;
    }

    at('health evidence blocker');

    await visible(page.getByText(
      'Missing independently verified signed health evidence.'
    ));

    await visible(
      page.getByText('Recorded owner: OSC-001')
    );

    const data = await api(caseApi + '/evaluation');

    assert.equal(data.decision.blocked, true);
    assert.equal(
      data.decision.reason,
      'missing_signed_health_evidence'
    );

    assert.equal(data.verifiedEvidence.length, 0);
    assert.equal(data.packetChecklist.length, 6);
    assert.equal(data.baseItemsVerified, false);
    assert.equal(data.submissionAuthorized, false);
    assert.equal(data.packetDeadline.due, '2026-09-30');

    const healthItem = data.packetChecklist.find(
      item => item.id === '04'
    );

    assert.equal(healthItem.status, 'not_verified');

    const consentItem = data.packetChecklist.find(
      item => item.id === '02'
    );

    if (phase === 'evaluation-restricted') {
      assert.equal(consentItem.status, 'restricted');
      assert.equal(consentItem.sourceBlobIds.length, 0);
    } else {
      assert.equal(consentItem.status, 'verified');
      assert.equal(consentItem.sourceBlobIds.length, 1);
    }

    await visible(
      page.locator('[data-checklist-item="04"]')
        .getByText('Verification required', { exact: true })
    );

    await visible(page.getByText(
      'Packet deadline: 2026-09-30',
      { exact: true }
    ));

    assert.equal(data.responsibility.status, 'resolved');
    assert.equal(data.responsibility.ownerId, 'M5-EVALUATOR');
    assert.equal(data.responsibility.hasOpenTask, false);

    await visible(page.getByText(
      'Eligible evaluator: M5-EVALUATOR',
      { exact: true }
    ));

    await visible(page.getByText(
      'Evaluation follow-up assignment is outstanding.',
      { exact: true }
    ));

    pass('original-mde-checklist-blocker');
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
      assert.equal(consent.currentAuthorityStatus, 'review_required');
      await visible(page.getByText(
        'Decision authority: Review required — do not rely on this consent',
        { exact: true }
      ));
      pass('historical-consent-authority-hold');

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

    // Execute the actual responsibility mutation through
    // the browser, not a test-only business endpoint.
    if (phase === 'evaluation-scoped') {
      at('accept persistent evaluation responsibility');

      await page.goto(
        origin + '/cases/DEMO-001/evaluation'
      );

      await visible(button('Accept evaluation follow-up'));
      await button('Accept evaluation follow-up').click();

      await visible(button(
        'Acknowledge and return to workspace'
      ));

      const assignmentPending = await pending();

      assert.equal(assignmentPending.state, 'confirmed');
      assert.equal(assignmentPending.expectedVersion, '0');
      assert.equal(
        assignmentPending.path,
        caseApi + '/evaluation/claim'
      );

      assert.ok(assignmentPending.requestKey);

      await page.reload();

      await visible(button(
        'Acknowledge and return to workspace'
      ));

      const recoveredAssignment = await pending();

      assert.equal(
        recoveredAssignment.requestKey,
        assignmentPending.requestKey
      );

      assert.equal(recoveredAssignment.state, 'confirmed');

      await screenshot('evaluation-assignment-recovery');

      pass('evaluation-assignment-recovery-survives-reload');

      // Leave the settled submission intact. The persistence
      // harness verifies recovery after browser sign-out,
      // replays the retained business identity and acknowledges.
    }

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

  async function billingCorrection(exactDuration = false) {
    await login('/queue');

    at('independent paid-line browser fixture');

    const prefix = exactDuration ? 'Q43B' : 'Q2B';
    const originalId = `${prefix}-ORIGINAL`;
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
      name: `Billing review - ${originalId}`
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
      .selectOption(`${prefix}-SIGNED-CORRECTION`);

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

    assert.equal(
      correction.line.countedMinutes,
      exactDuration ? 15 : 9
    );

    if (exactDuration) {
      const originalSource = originalBefore.sourceEntries
        .find(e => e.id === `${prefix}-E02`);

      const correctedSource = correction.sourceEntries
        .find(e => e.previousEventId === `${prefix}-E02`);

      assert.ok(originalSource);
      assert.ok(correctedSource);

      assert.equal(originalSource.recordedMinutes, 7);
      assert.equal(correctedSource.recordedMinutes, 6);

      assert.equal(originalSource.kind, 'staffing_call');
      assert.equal(correctedSource.kind, 'staffing_call');

      assert.equal(
        Date.parse(originalSource.end),
        Date.parse('2026-10-26T09:23:00-04:00')
      );

      assert.equal(
        Date.parse(correctedSource.end),
        Date.parse('2026-10-26T09:22:00-04:00')
      );

      const family = correction.trace.find(
        t => t.eventId === `${prefix}-E01`
      );

      const staffing = correction.trace.find(
        t => t.eventId === correctedSource.id
      );

      assert.equal(family.countedMinutes, 9);
      assert.equal(staffing.countedMinutes, 6);

      for (const [event, minutes] of [
        ['E03', 2], ['E04', 4], ['E05', 5]
      ]) {
        const entry = correction.sourceEntries.find(
          e => e.id === `${prefix}-${event}`
        );

        const trace = correction.trace.find(
          t => t.eventId === `${prefix}-${event}`
        );

        assert.equal(entry.recordedMinutes, minutes);
        assert.equal(trace.countedMinutes, 0);
        assert.equal(trace.disposition, 'excluded_activity');
      }

      await visible(page.getByText(
        'Excluded recorded minutes: 11',
        { exact: true }
      ));

      const correctedCard = page.locator('article')
        .filter({
          has: page.getByText(
            `Event ${correctedSource.id}`,
            { exact: true }
          )
        });

      await correctedCard.locator('summary')
        .filter({ hasText: 'Source interval and provenance' })
        .click();

      await visible(correctedCard.getByText(
        `Previous event: ${prefix}-E02`,
        { exact: true }
      ));

      pass('original-design-exact-15-minute-correction');
      pass('eleven-excluded-recorded-minutes-preserved');
      pass('immutable-source-interval-provenance-visible');
    }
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
      name: `Billing review - ${originalId}`
    }));

    await visible(page.getByText(/38\.18/).first());

    await screenshot('original-paid-preserved');

    pass('original-paid-record-immutable');
    pass('existing-M3-correction-preserved');

    await logout();
  }

  async function fixtureCheckpoint(action) {
    assert.ok(phase === 'security' || phase === 'temporary-coverage' || phase === 'primary-handoff' || phase === 'supervision');
    assert.ok((phase === 'temporary-coverage'
      ? ['revoke-coverage'] : phase === 'primary-handoff'
      ? ['revoke-primary-scope'] : phase === 'supervision' ? ['revoke-supervision-scope'] : ['revoke-assignment', 'expire-session']).includes(action));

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

  async function emergencyAdmin(revocation) {
    await login('/admin/emergency');

    at('emergency administrator workspace');

    await visible(page.getByRole('heading', {
      name: 'Emergency grants', exact: true
    }));

    const path='/api/workspace/emergency/admin/grants';

    const card=page.locator('article.emergency-grant')
      .filter({hasText:'Recipient: M5-EMERGENCY-BROWSER'});

    if (!revocation) {
      await page.getByLabel('Case reference').fill('DEMO-001');
      await page.getByLabel('Recipient account ID')
        .fill('M5-EMERGENCY-BROWSER');
      await page.getByLabel('Justification')
        .fill('Synthetic urgent coordination coverage');
      await page.getByLabel('Duration in minutes').fill('15');

      const result=page.waitForResponse(response =>
        new URL(response.url()).pathname===path &&
        response.request().method()==='POST');

      await button('Issue emergency grant').click();

      assert.equal((await result).status(),200);

      await visible(card);
      await visible(card.getByText('active',{exact:true}));

      const grants=await api(path);
      const matching=grants.filter(g =>
        g.recipientId==='M5-EMERGENCY-BROWSER');

      assert.equal(matching.length,1);
      assert.equal(matching[0].caseId,'DEMO-001');
      assert.equal(matching[0].scope,'coordination_summary');
      assert.equal(matching[0].durationMinutes,15);

      await screenshot('issued-grant');

      pass('actual-admin-browser-grant-creation');
    } else {
      await visible(card);

      await card.getByRole('button',{
        name:'Revoke grant',exact:true
      }).click();

      const result=page.waitForResponse(response =>
        new URL(response.url()).pathname.endsWith('/revoke') &&
        response.request().method()==='POST');

      await card.getByRole('button',{
        name:'Confirm revocation',exact:true
      }).click();

      assert.equal((await result).status(),200);

      await visible(card.getByText('revoked',{exact:true}));

      const grants=await api(path);
      const matching=grants.filter(g =>
        g.recipientId==='M5-EMERGENCY-BROWSER');

      assert.equal(matching.length,1);
      assert.equal(matching[0].disposition,'revoked');

      await screenshot('revoked-grant');

      pass('actual-admin-browser-grant-revocation');
    }

    await logout();
  }

  async function emergencyRecipient() {
    await login('/emergency');

    at('restricted recipient workspace');

    await page.bringToFront();

    await visible(page.getByRole('heading',{
      name:'Emergency access',exact:true
    }));

    const grants=await api('/api/workspace/emergency/grants');

    assert.equal(grants.length,1);
    assert.equal(grants[0].caseId,'DEMO-001');

    await button('Open restricted summary').click();

    const heading=page.getByRole('heading',{
      name:'Restricted coordination summary',exact:true
    });

    await visible(heading);

    await visible(page.getByText('Case: DEMO-001',{
      exact:true
    }));

    const summary=page.locator('article.emergency-summary');

    await visible(summary.getByText(
      'Outstanding coordination deadlines',{exact:true}
    ));

    assert.equal(await summary.locator('input,textarea').count(),0);

    await screenshot('restricted-summary');

    await heading.waitFor({
      state:'hidden',timeout:20000
    });

    pass('actual-recipient-browser-restricted-read');
    pass('short-lived-summary-cleared');

    await page.goto(origin+casePath);

    await visible(page.getByText(
      'You do not have access to this case.'
    ));

    pass('emergency-grant-does-not-create-case-assignment');

    await logout();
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

    at('review exact persisted follow-up task');

    const row = page.getByTestId(`task-${taskId}`);
    await visible(row);
    assert.equal(await row.count(), 1);

    const review = row.getByRole('button', {
      name: 'Review task',
      exact: true
    });

    await visible(review);
    await review.click();

    const workspace =
      page.getByTestId(`completion-${taskId}`);

    await visible(workspace);
    assert.equal(await workspace.count(), 1);
  }

  // Staffing detail is collapsed under each service row, also after a reload.
  async function openStaffingWork(service, serviceId) {
    const open = service.getByRole('button', {
      name: 'Open staffing work for ' + serviceId, exact: true
    });
    await visible(service);
    if (await open.count()) await open.click();
  }

  async function coordinator() {
    await login('/queue');

    at('assigned coordinator queue');

    await visible(page.locator(
      '[data-case-id="DEMO-001"]'+
      '[data-coordination-attention="monthly_conversation_missing"]'));

    pass('monthly-contact-action-visible-on-work-queue');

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

    let speech = page.locator('.service-card')
      .filter({ hasText: 'SVC-SPCH-001' });

    let special = page.locator('.service-card')
      .filter({ hasText: 'SVC-SI-001' });

    await visible(speech.getByText(
      'Not confirmed', { exact: true }
    ));

    await visible(special.getByText(
      /Confirmed: \d/
    ));

    await openStaffingWork(speech, 'SVC-SPCH-001');
    await openStaffingWork(special, 'SVC-SI-001');

    await visible(speech.getByText(
      /2x weekly, 30 minutes/
    ));

    await visible(speech.getByRole('heading', {
      name: 'Current staffing requirements'
    }));

    await visible(special.getByRole('heading', {
      name: 'Current staffing requirements'
    }));

    await visible(speech.getByText(
      /Current authorization: AUTH-SPCH-001/
    ));

    await visible(special.getByText(
      /Current authorization: AUTH-SI-001/
    ));

    await visible(speech.getByText(
      'Open first-visit commitments', { exact: true }
    ));

    const speechAuthority = await speech.locator(
      '[data-staffing-authority]'
    ).getAttribute('data-staffing-authority');

    if (speechAuthority === 'current') {
      await visible(speech.getByText(
        'Current authorized schedule: 2 visits per week, 30 minutes each',
        { exact: true }
      ));
    }

    pass('independent-service-authority-projection');
    pass('original-first-visit-commitment-retained');

    await visible(special.getByText(
      /2x weekly, 60 minutes/
    ));

    await visible(speech.getByText(
      'Home, mode: Home', { exact: true }
    ));

    await speech.getByText(
      'Service authority', { exact: true }
    ).click();

    await visible(speech.getByText(
      'Plan: IFSP-001 v1', { exact: true }
    ));

    await speech.getByText(
      'Service authority', { exact: true }
    ).click();

    await special.getByRole('link', {
      name: 'Review first-visit evidence', exact: true
    }).click();

    const firstVisitSource = page.locator('[id="source-SI-FIRST"]');

    await visible(firstVisitSource.getByText(
      'Event: SI-FIRST', { exact: true }
    ));

    pass('service-specific-schedule-and-source-inspection');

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
          'Not confirmed', { exact: true }
        ));

        await visible(recordedSpecial.getByText(
          /Confirmed: \d/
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
    await page.locator('#papone-recipient').selectOption('PRN-001');
    await page.locator('#papone-participant').selectOption('PRN-001');
    await page.locator('#papone-purpose').fill('Synthetic service start check');
    await page.locator('#papone-action').fill('Asked about actual visits');
    await page.locator('#papone-participantResponse').fill('No speech start reported');
    await page.locator('#papone-outcome').fill('Speech start unresolved');
    await page.locator('#papone-nextSteps').fill(commitment);
    await page.locator('#papone-evidence').fill('Current report and prior E01');
    await page.locator('#papone-evidence-event').selectOption('E01');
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

    // Locators from the closed Chromium page cannot be reused.
    speech = page.locator('.service-card')
      .filter({ hasText: 'SVC-SPCH-001' });

    special = page.locator('.service-card')
      .filter({ hasText: 'SVC-SI-001' });

    assert.equal(speech.page(), page);
    assert.equal(special.page(), page);
    pass('service-locators-rebound-after-browser-restart');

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

    at('structured PAPONE after durable recovery');
    assert.equal(event.papone.content.purpose,'Synthetic service start check');
    assert.equal(event.papone.content.participantResponse,'No speech start reported');
    assert.equal(event.participantId,'PRN-001');
    assert.equal(event.papone.content.evidenceEventId,'E01');
    assert.equal(event.papone.signatureStatus,'unsigned');
    assert.equal(event.papone.signedAt,null);
    assert.equal(event.papone.serviceRecipientName,'Maya Example');
    const notePanel=page.locator('[data-papone-note='+JSON.stringify(event.id)+']');
    await notePanel.getByText('Review PAPONE note (unsigned)',{exact:true}).click();
    await visible(notePanel.getByText('Copy unsigned note',{exact:true}));
    assert.match(await notePanel.locator('pre').innerText(),/Signing time: \[Not signed\]/);
    await notePanel.getByText('Review PAPONE note (unsigned)',{exact:true}).click();
    pass('structured-papone-and-metadata-recovered');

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

    at('enter completion evidence for exact task');

    await page.locator('#completion-text')
      .fill(evidenceText);

    await localTime('#completion-time', -120000);

    at('submit completion evidence');

    await button('Save completion evidence').click();

    at('acknowledge confirmed completion receipt');

    await acknowledge();

    at('read persisted completion evidence');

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

    at('inspect recorded evidence before explicit closure');

    await reviewTask(task.id);

    const completion =
      page.getByTestId(`completion-${task.id}`);

    const evidenceSelect =
      completion.locator('#closing-evidence');

    await visible(evidenceSelect);
    await evidenceSelect.selectOption(evidence.id);

    await visible(completion.getByText(
      evidenceText, { exact: true }
    ));

    const afterSelection = await api(coordinatorApi);
    const selectedTask = afterSelection.history.tasks.find(
      item => item.id === task.id
    );

    assert.equal(selectedTask.status, 'open');
    assert.equal(selectedTask.closingEvidenceEventId, null);

    await screenshot('completion-evidence');

    pass('completion-evidence-does-not-close-task');

    at('explicit task closure');

    await reviewTask(task.id);

    await visible(page.locator('#closing-evidence'));

    await page.locator('#closing-evidence')
      .selectOption(evidence.id);

    at('submit explicit evidence-backed task closure');

    await button(
      'Close task with selected evidence'
    ).click();

    at('acknowledge confirmed task closure');

    await acknowledge();

    at('verify persisted closure and history invariants');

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

    at('unanswered contact and voicemail retry');

    const beforeRetry = await api(coordinatorApi);

    const speechTask = beforeRetry.history.tasks.find(
      item => item.id === 'TASK-SPCH-FIRST'
    );

    assert.ok(speechTask);
    assert.equal(speechTask.status, 'open');
    assert.equal(speechTask.closingEvidenceEventId, null);

    for (const attempt of [
      {
        label: 'Unanswered call - no message left',
        kind: 'contact_attempt',
        channel: 'phone_attempt',
        fact: 'Q43 synthetic unanswered family call',
        commitment: 'Retry the unanswered family call'
      },
      {
        label: 'Voicemail',
        kind: 'voicemail',
        channel: 'voicemail',
        fact: 'Q43 synthetic voicemail left',
        commitment: 'Retry after the voicemail'
      }
    ]) {
      at(`${attempt.kind}: open contact documentation`);
      await button('Document contact').click();

      at(`${attempt.kind}: select activity and enter details`);
      await page.locator('#activity').selectOption({
        label: attempt.label
      });

      await localTime('#activity-time', -240000);
      await localTime('#activity-start', -240000);
      await localTime('#activity-end', -180000);

      await page.locator('#fact-0').fill(attempt.fact);
      await page.locator('#source-0').selectOption('osc');
      await page.locator('#commitment').fill(attempt.commitment);

      await localTime('#commitment-due', 86400000);

      at(`${attempt.kind}: save contact and retry commitment`);
      await button('Save confirmed contact').click();

      at(`${attempt.kind}: acknowledge confirmed receipt`);
      await acknowledge();

      at(`${attempt.kind}: read persisted contact and retry`);
      const current = await api(coordinatorApi);

      const matching = current.history.events.filter(event =>
        event.confirmedFacts.some(fact =>
          fact.text === attempt.fact)
      );

      assert.equal(matching.length, 1);

      const contact = matching[0];

      assert.equal(contact.kind, attempt.kind);
      assert.equal(contact.channel, attempt.channel);
      assert.equal(contact.papone.content.participantResponse,null);
      assert.equal(contact.participantId,null);
      assert.equal(contact.papone.signatureStatus,'unsigned');

      at(`${attempt.kind}: verify exact history record and attribution`);

      const record = page.locator(
        '[id=' + JSON.stringify('source-' + contact.id) + ']'
      );

      await visible(record);
      assert.equal(await record.count(), 1);

      const factRow = record.locator('p').filter({
        hasText: attempt.fact
      });

      await visible(factRow);
      assert.equal(await factRow.count(), 1);

      const renderedFact = await factRow.evaluate(node =>
        Array.from(node.childNodes)
          .filter(child => child.nodeType === 3)
          .map(child => child.textContent)
          .join('').trim()
      );

      assert.equal(renderedFact, attempt.fact);

      const attribution =
        factRow.locator('.fact-attribution');

      await visible(attribution);

      assert.equal(
        (await attribution.textContent()).trim(),
        'Reported by: osc'
      );

      at(`${attempt.kind}: verify retry task and original deadline`);

      const retry = current.history.tasks.find(
        item => item.id === 'followup-' + contact.id
      );

      assert.ok(retry);
      assert.equal(retry.status, 'open');
      assert.equal(retry.ownerId, 'OSC-001');
      assert.equal(retry.closingEvidenceEventId, null);

      assert.equal(
        retry.deadlineBasis,
        `event_commitment:${contact.id}:commitment`
      );

      const unchanged = current.history.tasks.find(
        item => item.id === speechTask.id
      );

      assert.equal(unchanged.status, 'open');
      assert.equal(unchanged.dueAt, speechTask.dueAt);
      assert.equal(unchanged.version, speechTask.version);
      assert.equal(unchanged.closingEvidenceEventId, null);
    }

    const afterRetry = await api(coordinatorApi);

    assert.equal(
      afterRetry.history.events.length,
      beforeRetry.history.events.length + 2
    );

    assert.equal(
      afterRetry.history.tasks.length,
      beforeRetry.history.tasks.length + 2
    );

    const staffingAfterRetry = await api(caseApi + '/staffing');

    const speechAfterRetry = staffingAfterRetry.decision.services
      .find(service => service.serviceId === 'SVC-SPCH-001');

    const specialAfterRetry = staffingAfterRetry.decision.services
      .find(service => service.serviceId === 'SVC-SI-001');

    assert.equal(speechAfterRetry.firstVisitConfirmed, false);
    assert.equal(specialAfterRetry.firstVisitConfirmed, true);

    pass('unanswered-attempt-and-retry-atomic');
    pass('voicemail-and-retry-atomic');
    pass('retry-preserves-original-first-visit-task');

    at('verify active staffing page after browser restart');
    assert.equal(speech.page(), page);
    assert.equal(special.page(), page);
    assert.equal(page.isClosed(), false);
    await openStaffingWork(speech, 'SVC-SPCH-001');
    await openStaffingWork(special, 'SVC-SI-001');

    at('source-bound staffing preferences, offer and family response');
    const speechReports = speech.locator('[data-staffing-reports]');
    async function fillReport(operation, speaker, note) {
      at('staffing report editor: '+operation);
      const form = speechReports.locator(`[data-staffing-editor="${operation}"]`);
      if (speaker) await form.getByLabel(operation === 'record_offer'
        ? 'Reporting provider ID' : 'Case-linked family speaker ID').fill(speaker);
      await form.getByLabel('Report occurrence (ISO timestamp with offset)').fill(new Date(Date.now()-1000).toISOString());
      await form.getByLabel('Actual reported facts',{exact:true}).fill(note);
      return form;
    }
    async function slot(form, day, start, end, index) {
      at('staffing weekly slot '+index);
      await form.getByRole('button',{name:'Add weekly slot',exact:true}).click();
      await form.getByRole('combobox',{name:`Day ${index}`,exact:true}).selectOption(String(day));
      await form.getByLabel(`Start ${index}`,{exact:true}).fill(start);
      await form.getByLabel(`End ${index}`,{exact:true}).fill(end);
    }
    async function saveStaffing(form, reload=false) {
      at('staffing report persistence and recovery');
      await form.getByRole('checkbox').check();
      await form.getByRole('button',{name:'Save staffing report',exact:true}).click();
      await visible(button('Acknowledge and return to workspace'));
      const entry=await pending();
      assert.equal(entry.state,'confirmed');
      if (reload) {
        await page.reload();
        await visible(button('Acknowledge and return to workspace'));
        assert.equal((await pending()).requestKey,entry.requestKey);
      }
      await acknowledge();
      await openStaffingWork(speech, 'SVC-SPCH-001');
      await openStaffingWork(special, 'SVC-SI-001');
    }
    await speechReports.getByRole('button',{name:'Record family preferences',exact:true}).click();
    const preferenceForm=await fillReport('preferences','PRN-001','Synthetic family reports home visits after 3pm.');
    await preferenceForm.getByLabel('Allowed modes (comma separated)').fill('home');
    await preferenceForm.getByLabel('Allowed locations (comma separated)').fill('home');
    await preferenceForm.getByLabel('Required language code').fill('en');
    await slot(preferenceForm,1,'15:00','18:00',1);
    await slot(preferenceForm,3,'15:00','18:00',2);
    await saveStaffing(preferenceForm,true);
    await visible(speechReports.getByText('Reported family preferences (version 1)',{exact:true}));
    await speechReports.getByRole('button',{name:'Open staffing search',exact:true}).click();
    await saveStaffing(await fillReport('open_search',null,'Synthetic speech search requested.'));
    await speechReports.getByRole('button',{name:'Record provider offer',exact:true}).click();
    const offerForm=await fillReport('record_offer','AGY-A-STAFFER-001','Synthetic provider reports one compatible weekly visit.');
    await offerForm.getByLabel('Offered mode',{exact:true}).fill('home');
    await offerForm.getByLabel('Offered location',{exact:true}).fill('home');
    await offerForm.getByLabel('Reported language codes (comma separated)').fill('en');
    await offerForm.getByLabel('Available from',{exact:true}).fill(speechAfterRetry.planning.businessDate);
    await offerForm.getByLabel('Offer expiry (ISO timestamp with offset)').fill(new Date(Date.now()+7200000).toISOString());
    await slot(offerForm,1,'15:00','15:30',1);
    await saveStaffing(offerForm,true);
    await visible(speechReports.getByText('1 compatible reported weekly visits; 1 remaining weekly visits',{exact:true}));
    await speechReports.getByRole('button',{name:'Record provider offer',exact:true}).click();

    const secondOfferForm=await fillReport(
      'record_offer','M5-SECOND-STAFFER',
      'Synthetic second provider reports one Wednesday visit.');

    await secondOfferForm.getByLabel('Offered mode',{exact:true}).fill('home');
    await secondOfferForm.getByLabel('Offered location',{exact:true}).fill('home');
    await secondOfferForm.getByLabel('Reported language codes (comma separated)').fill('en');
    await secondOfferForm.getByLabel('Available from',{exact:true}).fill(speechAfterRetry.planning.businessDate);
    await secondOfferForm.getByLabel('Offer expiry (ISO timestamp with offset)').fill(new Date(Date.now()+7200000).toISOString());
    await slot(secondOfferForm,3,'15:00','15:30',1);
    await saveStaffing(secondOfferForm,true);

    const coverage=speechReports.locator('[data-staffing-coverage]');

    await visible(coverage.getByText(
      /Potential compatible visits: 2; unmatched potential need: 0/
    ));

    const firstOffer=speechReports.locator('[data-offer-revision="2"]');
    const secondOffer=speechReports.locator('[data-offer-revision="3"]');

    await firstOffer.getByRole('button',{
      name:'Record family response',exact:true
    }).click();

    const choiceForm=await fillReport('record_family_choice','PRN-001','Synthetic family accepts reported partial offer.');
    await choiceForm.getByRole('combobox',{name:'Actual response to offer 2',exact:true}).selectOption('accept');
    await saveStaffing(choiceForm,true);

    at('persisted family selection readback');

    const selectedRead=(await api(caseApi+'/staffing'))
      .decision.services.find(item=>item.serviceId==='SVC-SPCH-001');

    assert.equal(
      selectedRead.reports.offers.find(item=>item.revision===2).response,
      'selected'
    );

    assert.equal(
      selectedRead.reports.offers.find(item=>item.revision===3).response,
      'pending'
    );

    pass('older-offer-selection-persisted-exactly');

    await visible(firstOffer.getByText('Family response: Selected',{exact:true}));

    await secondOffer.getByRole('button',{
      name:'Record family response',exact:true
    }).click();

    const declineForm=await fillReport(
      'record_family_choice','PRN-001',
      'Synthetic family declines the second provider.');

    await declineForm.getByRole('combobox',{name:'Actual response to offer 3',exact:true}).selectOption('decline');

    await saveStaffing(declineForm,true);

    at('persisted independent family response readback');

    const declinedRead=(await api(caseApi+'/staffing'))
      .decision.services.find(item=>item.serviceId==='SVC-SPCH-001');

    assert.equal(
      declinedRead.reports.offers.find(item=>item.revision===2).response,
      'selected'
    );

    assert.equal(
      declinedRead.reports.offers.find(item=>item.revision===3).response,
      'declined'
    );

    pass('independent-offer-responses-persisted-exactly');

    await visible(firstOffer.getByText('Family response: Selected',{exact:true}));
    await visible(secondOffer.getByText('Family response: Declined',{exact:true}));

    await visible(coverage.getByText(
      /Potential compatible visits: 1; unmatched potential need: 1/
    ));

    await visible(coverage.getByText(
      /Family-selected compatible visits: 1; remaining selected need: 1/
    ));

    await visible(firstOffer.getByText(
      '1 compatible reported weekly visits; 1 remaining weekly visits',
      {exact:true}
    ));

    pass('concurrent-provider-offers-independent');
    pass('family-response-targets-exact-older-offer');
    pass('declining-one-offer-preserves-other-selection');

    const deliveryPanel=speech.locator('[data-staffing-delivery]');

    async function saveDelivery(form) {
      await form.getByRole('checkbox').check();

      await form.getByRole('button',{
        name:'Save delivery report',exact:true
      }).click();

      await visible(button('Acknowledge and return to workspace'));

      const entry=await pending();
      assert.equal(entry.state,'confirmed');

      await page.reload();
      await visible(button('Acknowledge and return to workspace'));
      assert.equal((await pending()).requestKey,entry.requestKey);

      await acknowledge();
      await openStaffingWork(speech, 'SVC-SPCH-001');
      await openStaffingWork(special, 'SVC-SI-001');
    }

    await deliveryPanel.getByRole('button',{
      name:'Record provider commitment',exact:true
    }).click();

    const commitmentForm=deliveryPanel.locator(
      '[data-delivery-editor="provider_commitment"]');

    await commitmentForm.getByLabel(
      'Report occurrence (ISO timestamp with offset)'
    ).fill(new Date(Date.now()-1000).toISOString());

    await commitmentForm.getByLabel('Actual reported facts',{exact:true}).fill(
      'Synthetic provider reports commitment to selected partial offer.');

    await saveDelivery(commitmentForm);

    await deliveryPanel.getByRole('button',{
      name:'Record planned start',exact:true
    }).click();

    const planForm=deliveryPanel.locator(
      '[data-delivery-editor="plan_start"]');

    const plannedDate=new Date(
      speechAfterRetry.planning.businessDate+'T12:00:00Z');

    plannedDate.setUTCDate(plannedDate.getUTCDate()+
      ((8-plannedDate.getUTCDay())%7)+7);

    const localDay=plannedDate.toISOString().slice(0,10);

    const offset=new Intl.DateTimeFormat('en-US',{
      timeZone:'America/New_York',timeZoneName:'longOffset'
    }).formatToParts(plannedDate)
      .find(part=>part.type==='timeZoneName').value.replace('GMT','');

    await planForm.getByLabel(
      'Report occurrence (ISO timestamp with offset)'
    ).fill(new Date(Date.now()-1000).toISOString());

    await planForm.getByLabel(
      'Planned appointment (ISO timestamp with offset)'
    ).fill(`${localDay}T15:00:00${offset}`);

    await planForm.getByLabel('Actual reported facts',{exact:true}).fill(
      'Synthetic provider reports planned appointment.');

    await saveDelivery(planForm);

    await visible(deliveryPanel.locator('[data-delivery-offer="2"]')
      .getByText('Start planned',{exact:true}));

    await visible(speech.getByText(
      'Not confirmed',{exact:true}));

    pass('provider-commitment-separate-from-family-selection');
    pass('planned-appointment-does-not-establish-delivery');
    pass('delivery-report-recovery-survives-reload');

    const specialDelivery=special.locator(
      '[data-staffing-delivery]');

    const specialReports=special.locator(
      '[data-staffing-reports]');

    await specialDelivery.getByRole('button',{
      name:'Report service interruption',exact:true
    }).click();

    const interruptionForm=specialDelivery.locator(
      '[data-delivery-editor="interruption"]');

    await interruptionForm.getByLabel(
      'Reporting participant ID',{exact:true}
    ).fill('PRN-001');

    await interruptionForm.getByLabel(
      'Report occurrence (ISO timestamp with offset)'
    ).fill(new Date(Date.now()-1000).toISOString());

    await interruptionForm.getByLabel('Actual reported facts',{exact:true}).fill(
      'Synthetic family reports interruption of special instruction.');

    await saveDelivery(interruptionForm);

    await visible(specialDelivery.locator(
      '[data-replacement-status="required"]'));

    await specialReports.getByRole('button',{
      name:'Open replacement search',exact:true
    }).click();

    const replacementForm=specialReports.locator(
      '[data-staffing-editor="open_replacement_search"]');

    await replacementForm.getByLabel(
      'Report occurrence (ISO timestamp with offset)'
    ).fill(new Date(Date.now()-1000).toISOString());

    await replacementForm.getByLabel('Actual reported facts',{exact:true}).fill(
      'Synthetic replacement search after reported interruption.');

    await saveStaffing(replacementForm,true);

    await visible(specialDelivery.locator(
      '[data-replacement-status="search_open"]'));

    await visible(special.getByText(
      'Confirmed: 2026-10-15',{exact:true}));

    const continuityRead=await api(caseApi+'/staffing');

    const retainedSpecial=continuityRead.decision.services.find(
      item=>item.serviceId==='SVC-SI-001');

    assert.equal(retainedSpecial.firstVisitConfirmed,true);
    assert.equal(retainedSpecial.firstVisitOn,'2026-10-15');
    assert.equal(retainedSpecial.delivery.history[0].offerRevision,0);
    assert.equal(retainedSpecial.delivery.history[0].providerId,'');
    assert.equal(retainedSpecial.delivery.replacement.searchOpen,true);

    pass('historical-service-interruption-without-invented-offer');
    pass('replacement-search-preserves-verified-first-visit');
    pass('continuity-recovery-survives-reload');

    at('reported service timing evidence');
    const timingPanel=speech.locator('[data-staffing-timing]');

    await timingPanel.getByRole('button',{
      name:'Record timing evidence',exact:true
    }).click();

    const timingForm=timingPanel.locator('[data-timing-editor]');

    await timingForm.getByLabel(
      'Reported parent signature date',{exact:true}
    ).fill('2026-10-12');

    await timingForm.getByLabel(
      'Reported written consent date',{exact:true}
    ).fill('2026-10-12');

    await timingForm.getByLabel(
      'Reported projected initiation date',{exact:true}
    ).fill('2026-10-12');

    await timingForm.getByRole('combobox',{name:'Device applicability',exact:true}).selectOption('ordinary');

    await timingForm.getByLabel(
      'Reported source reference',{exact:true}
    ).fill('SYNTHETIC-IFSP-TIMING');

    await timingForm.getByLabel(
      'Report occurrence (ISO timestamp with offset)'
    ).fill(new Date(Date.now()-1000).toISOString());

    await timingForm.getByLabel(
      'Actual reported timing facts',{exact:true}
    ).fill('Synthetic reported timing evidence.');

    await timingForm.getByRole('checkbox').check();

    await timingForm.getByRole('button',{
      name:'Save timing report',exact:true
    }).click();

    await visible(button('Acknowledge and return to workspace'));

    const timingPending=await pending();
    assert.equal(timingPending.state,'confirmed');

    await page.reload();

    await visible(button('Acknowledge and return to workspace'));

    assert.equal(
      (await pending()).requestKey,timingPending.requestKey);

    await acknowledge();
    await openStaffingWork(speech, 'SVC-SPCH-001');
    await openStaffingWork(special, 'SVC-SI-001');

    await visible(timingPanel.getByText(
      'Provisional NYC expectation: 2026-10-26',{exact:true}));

    await visible(timingPanel.getByText(
      'Provisional state outside limit: 2026-11-11',{exact:true}));

    await visible(timingPanel.getByText(
      'Earliest ordinary-policy date: 2026-10-26',{exact:true}));

    pass('distinct-start-clock-anchors-retained');
    pass('timing-calculations-require-independent-review');
    pass('timing-report-recovery-survives-reload');

    await visible(timingPanel.locator(
      '[data-timing-review="independent_review_pending"]'));

    await visible(timingPanel.getByText(
      'Review required: Parent signature',{exact:true}));

    assert.equal(await timingPanel.getByRole('button',{
      name:'Verify timing evidence',exact:true
    }).count(),0);

    pass('independent-review-required-in-coordinator-workspace');

    await visible(speech.locator('[data-original-timing-review]'));

    pass('original-timing-review-remains-visible');

    at('monthly monitoring conversation and recovery');
    const monitorPanel=page.locator('[data-monthly-monitoring]');

    await monitorPanel.getByRole('button',{
      name:'Record monthly conversation',exact:true
    }).click();

    const monthlyForm=monitorPanel.locator(
      '[data-monitoring-editor="conversation"]');

    await monthlyForm.getByLabel(
      'Case-linked family speaker ID',{exact:true}
    ).fill('PRN-001');

    await monthlyForm.getByLabel(
      'Report occurrence (ISO timestamp with offset)'
    ).fill(new Date(Date.now()-1000).toISOString());

    await monthlyForm.getByLabel(
      'Actual contact facts',{exact:true}
    ).fill('Synthetic monthly family conversation.');

    const monthlyServices=monthlyForm.locator('[data-monitoring-service]');

    assert.equal(await monthlyServices.count(),
      staffingAfterRetry.decision.monitoring.currentRoster.length);

    for (const serviceForm of await monthlyServices.all()) {
      assert.equal(await serviceForm.getByRole('combobox',{name:'Current family satisfaction',exact:true}).inputValue(),'not_discussed');

      const serviceId=await serviceForm.getAttribute(
        'data-monitoring-service');

      await serviceForm.getByRole('combobox',{name:'Reported delivery',exact:true}).selectOption(serviceId==='SVC-SPCH-001'
        ? 'waiting' : 'receiving');

      await serviceForm.getByLabel(
        'Reported service facts',{exact:true}
      ).fill('Synthetic service status reported.');
    }

    await monthlyForm.getByLabel(
      'Child progress in daily routines',{exact:true}
    ).fill('Synthetic family routine report.');

    await monthlyForm.getByLabel(
      'New outstanding question or concern',{exact:true}
    ).fill('When will the remaining speech visits begin?');

    const monthlyNext=new Date(
      speechAfterRetry.planning.businessDate+'T12:00:00Z');

    monthlyNext.setUTCDate(monthlyNext.getUTCDate()+2);

    const firstContactDate=monthlyNext.toISOString().slice(0,10);

    await monthlyForm.getByLabel(
      'Next contact date',{exact:true}
    ).fill(firstContactDate);

    await monthlyForm.getByLabel(
      'Next contact basis (family need, plan or policy)'
    ).fill('Synthetic family requests a follow-up.');

    async function saveMonitoring(form) {
      await form.getByRole('checkbox').check();

      await form.getByRole('button',{
        name:'Save monitoring report',exact:true
      }).click();

      await visible(button('Acknowledge and return to workspace'));

      const entry=await pending();
      assert.equal(entry.state,'confirmed');

      await page.reload();
      await visible(button('Acknowledge and return to workspace'));

      assert.equal((await pending()).requestKey,entry.requestKey);

      await acknowledge();
      await openStaffingWork(speech, 'SVC-SPCH-001');
      await openStaffingWork(special, 'SVC-SI-001');
    }

    await saveMonitoring(monthlyForm);

    await monitorPanel.getByRole('button',{
      name:'Record unsuccessful monitoring attempt',exact:true
    }).click();

    const attemptForm=monitorPanel.locator(
      '[data-monitoring-editor="attempt"]');

    assert.equal(await attemptForm.locator(
      '[data-monitoring-service]').count(),0);

    await attemptForm.getByLabel(
      'Report occurrence (ISO timestamp with offset)'
    ).fill(new Date(Date.now()-1000).toISOString());

    await attemptForm.getByLabel(
      'Actual contact facts',{exact:true}
    ).fill('Synthetic unanswered follow-up attempt.');

    monthlyNext.setUTCDate(monthlyNext.getUTCDate()+3);

    await attemptForm.getByLabel(
      'Next contact date',{exact:true}
    ).fill(monthlyNext.toISOString().slice(0,10));

    await attemptForm.getByLabel(
      'Next contact basis (family need, plan or policy)'
    ).fill('Synthetic reported retry date.');

    await saveMonitoring(attemptForm);

    const monthlyRead=(await api(caseApi+'/staffing'))
      .decision.monitoring;

    assert.equal(monthlyRead.version,2);
    assert.equal(monthlyRead.currentConversation.version,1);
    assert.equal(monthlyRead.openConcerns.length,1);
    assert.equal(monthlyRead.nextContactOn,firstContactDate);
    assert.equal(monthlyRead.history[0].report.contactOutcome,'attempt');
    assert.equal(monthlyRead.history[0].report.services.length,0);

    pass('monthly-conversation-covers-service-roster');
    pass('monthly-satisfaction-not-prefilled-from-history');
    pass('monitoring-attempt-retains-concerns-and-contact-date');
    pass('monthly-monitoring-recovery-survives-reload');

    at('least-disclosure capacity outreach');
    const outreachPanel=speech.locator('[data-staffing-outreach]');

    await outreachPanel.getByRole('button',{
      name:'Prepare or record capacity outreach',exact:true
    }).click();

    const outreachForm=outreachPanel.locator('[data-outreach-editor]');

    assert.equal(await outreachForm.locator(
      '[data-outreach-generic-inquiry]').count(),0);

    await outreachForm.getByLabel(
      'Verified staff recipient ID',{exact:true}
    ).fill('AGY-A-STAFFER-001');

    await outreachForm.getByLabel(
      'Reported recipient approval reference',{exact:true}
    ).fill('SYNTHETIC-RECIPIENT-APPROVAL');

    await outreachForm.getByRole('combobox',{name:'Approved outreach channel',exact:true}).selectOption('phone');

    await outreachForm.getByLabel(
      'Reported channel approval reference',{exact:true}
    ).fill('SYNTHETIC-CHANNEL-APPROVAL');

    await outreachForm.getByRole('checkbox').nth(0).check();

    assert.equal(await outreachForm.locator(
      '[data-outreach-generic-inquiry]').count(),0);

    await outreachForm.getByRole('checkbox').nth(1).check();

    const genericPreview=outreachForm.locator(
      '[data-outreach-generic-inquiry]');

    await visible(genericPreview);

    await visible(genericPreview.getByText(
      'Are you currently accepting new referrals? '+
      'Please confirm general availability through your approved intake channel.',
      {exact:true}));

    const genericText=await genericPreview.innerText();

    assert.ok(!genericText.includes('DEMO-001'));
    assert.ok(!genericText.includes('SVC-SPCH-001'));
    assert.ok(!genericText.includes('PRN-001'));
    assert.ok(!genericText.includes('AGY-A-STAFFER-001'));

    await outreachForm.getByRole('combobox',{name:'Reported outreach outcome',exact:true}).selectOption('reported_capacity_lead');

    await outreachForm.getByLabel(
      'Report occurrence (ISO timestamp with offset)'
    ).fill(new Date(Date.now()-1000).toISOString());

    await outreachForm.getByLabel(
      'Internal outreach facts (not for disclosure)',{exact:true}
    ).fill('Synthetic general capacity response.');

    await outreachForm.getByRole('button',{
      name:'Save outreach report',exact:true
    }).click();

    await visible(button('Acknowledge and return to workspace'));

    const outreachPending=await pending();

    assert.equal(outreachPending.state,'confirmed');

    await page.reload();

    await visible(button('Acknowledge and return to workspace'));

    assert.equal(
      (await pending()).requestKey,outreachPending.requestKey);

    await acknowledge();
    await openStaffingWork(speech, 'SVC-SPCH-001');
    await openStaffingWork(special, 'SVC-SI-001');

    const outreachRead=(await api(caseApi+'/staffing'))
      .decision.services.find(item=>item.serviceId==='SVC-SPCH-001');

    assert.equal(outreachRead.outreach.version,1);
    assert.equal(outreachRead.outreach.identifyingDisclosureAllowed,false);
    assert.equal(outreachRead.outreach.history[0].capacityLeadOnly,true);
    assert.equal(outreachRead.firstVisitConfirmed,false);

    pass('outreach-requires-recipient-channel-confirmation');
    pass('generic-inquiry-excludes-case-identifiers');
    pass('capacity-lead-is-not-provider-acceptance');
    pass('outreach-recovery-survives-reload');

    at('operational queue and contact commitment readback');
    const operationalQueue=await api('/api/workspace/queue');

    const demoOperationalAttention=operationalQueue.attention.filter(
      item=>item.caseId==='DEMO-001');

    assert.ok(demoOperationalAttention.some(item=>
      item.kind==='family_concerns_outstanding'));

    assert.equal(
      demoOperationalAttention.find(
        item=>item.kind==='monthly_next_contact').dueOn,
      firstContactDate);

    assert.ok(!demoOperationalAttention.some(item=>
      item.kind==='monthly_conversation_missing'));

    await page.goto(origin+'/queue');

    await visible(page.locator(
      '[data-case-id="DEMO-001"]'+
      '[data-coordination-attention="family_concerns_outstanding"]'));

    const nextContactAttention=page.locator(
      '[data-case-id="DEMO-001"]'+
      '[data-coordination-attention="monthly_next_contact"]');

    await visible(nextContactAttention);

    assert.equal(
      await nextContactAttention.locator('time').getAttribute('datetime'),
      firstContactDate);

    await nextContactAttention.getByRole('link').click();

    await visible(page.locator('[data-monthly-monitoring]'));

    pass('monitoring-concerns-propagate-to-operational-queue');
    pass('operational-queue-retains-recorded-contact-date');
    pass('operational-attention-navigates-to-assigned-case');
    await visible(speech.getByText('Not confirmed',{exact:true}));
    pass('staffing-structured-reports-and-partial-capacity');
    pass('staffing-durable-recovery-survives-reload');
    pass('family-response-does-not-establish-delivery');

    at('PAPONE actual clipboard and linked correction');

    await page.goto(origin + casePath);

    const paponeBefore=await api(coordinatorApi);
    const originalNote=paponeBefore.history.events.find(
      item=>item.id===event.id);

    assert.ok(originalNote?.papone);
    assert.equal(originalNote.papone.signatureStatus,'unsigned');

    await context.grantPermissions(
      ['clipboard-read','clipboard-write'],{origin});

    await page.bringToFront();

    async function verifyPaponeCopy(note,snapshot) {
      const panel=page.locator(
        '[data-papone-note='+JSON.stringify(note.id)+']');

      await visible(panel);

      if (!(await panel.getAttribute('open') !== null)) {
        await panel.locator('summary').click();
      }

      const expectedText=await panel.locator('pre').textContent();

      assert.ok(expectedText);

      await panel.getByRole('button',{
        name:'Copy unsigned note',exact:true
      }).click();

      await visible(panel.getByText(
        'Unsigned note copied. No external submission or signature.',
        {exact:true}));

      const copied=await page.evaluate(
        ()=>navigator.clipboard.readText());

      const reference=note.papone.content.evidenceEventId;

      const warning=reference &&
        !snapshot.history.events.some(item=>item.id===reference)
          ? '\nSupporting event no longer current; review required.'
          : '';

      assert.equal(copied,expectedText+warning);

      for(const value of [
        'Case ID: DEMO-001',
        'Event ID: '+note.id,
        'Service recipient: Maya Example',
        'Actual participant: Avery Example',
        'Author: ',
        'Title: ',
        'Created: ',
        'Start: ',
        'End: ',
        'Signature status: unsigned',
        'Signing time: [Not signed]',
        'Purpose',
        'Action',
        'Participant and actual response',
        'Outcome',
        'Next steps',
        'Evidence',
        'Atomic follow-up fact: commitment'
      ]) assert.ok(copied.includes(value));

      assert.ok(copied.includes(note.papone.content.outcome));
      assert.ok(copied.includes(note.papone.commitmentDueAt));
    }

    await verifyPaponeCopy(originalNote,paponeBefore);
    pass('papone-actual-clipboard-metadata-intact');

    const originalRecord=page.locator(
      '[id='+JSON.stringify('source-'+originalNote.id)+']');

    await originalRecord.getByRole('button',{
      name:'Correct PAPONE narrative',exact:true
    }).click();

    assert.equal(await page.locator('#activity').isDisabled(),true);
    assert.equal(await page.locator('#activity-time').isDisabled(),true);
    assert.equal(await page.locator('#activity-start').isDisabled(),true);
    assert.equal(await page.locator('#activity-end').isDisabled(),true);
    assert.equal(await page.locator('#fact-0').isDisabled(),true);
    assert.equal(await page.locator('#papone-participant').isDisabled(),true);

    assert.equal(
      await page.locator('#papone-outcome').inputValue(),
      originalNote.papone.content.outcome);

    const amendedOutcome=
      'Synthetic clarified PAPONE outcome; speech remains unresolved.';

    await page.locator('#papone-outcome').fill(amendedOutcome);

    at('PAPONE correction recovery preparation');

    const prepareResponse=page.waitForResponse(response=>
      response.url()===origin+recoveryPath+'/prepare' &&
      response.request().method()==='POST');

    await button('Save linked narrative correction').click();

    const preparedCorrection=await prepareResponse;
    console.log('PAPONE_PREPARE_HTTP_STATUS: '+preparedCorrection.status());
    assert.equal(preparedCorrection.status(),200);

    const correctionEnvelope=await preparedCorrection.json();

    assert.equal(
      correctionEnvelope.pending.expectedVersion,originalNote.id);

    pass('papone-recovery-predecessor-bound');

    at('PAPONE correction confirmed execution');

    await visible(button('Acknowledge and return to workspace'));

    const correctionPending=await pending();
    assert.equal(correctionPending.state,'confirmed');

    await page.reload();

    await visible(button('Acknowledge and return to workspace'));

    assert.equal(
      (await pending()).requestKey,correctionPending.requestKey);

    await acknowledge();

    const paponeAfter=await api(coordinatorApi);

    const correctedNote=paponeAfter.history.events.find(
      item=>item.previousEventId===originalNote.id);

    assert.ok(correctedNote?.papone);
    assert.notEqual(correctedNote.id,originalNote.id);

    assert.equal(
      correctedNote.papone.content.outcome,amendedOutcome);

    assert.deepEqual(correctedNote.papone.content,{
      ...originalNote.papone.content,outcome:amendedOutcome
    });

    for(const field of [
      'caseId','kind','channel','authorId','participantId',
      'start','end','businessEffectiveAt','sourceBlobId'
    ]) assert.equal(correctedNote[field],originalNote[field]);

    assert.deepEqual(
      correctedNote.confirmedFacts,originalNote.confirmedFacts);

    assert.equal(
      correctedNote.papone.commitmentDueAt,
      originalNote.papone.commitmentDueAt);

    assert.equal(correctedNote.papone.signatureStatus,'unsigned');
    assert.equal(correctedNote.papone.signedAt,null);

    assert.equal(
      paponeAfter.history.events.length,
      paponeBefore.history.events.length);

    assert.deepEqual(
      paponeAfter.history.tasks,paponeBefore.history.tasks);

    assert.ok(!paponeAfter.history.events.some(
      item=>item.id===originalNote.id));

    const historicalNote=paponeAfter.paponeHistory.find(
      item=>item.id===originalNote.id);

    assert.ok(historicalNote?.papone);

    assert.deepEqual(
      historicalNote.papone,originalNote.papone);

    pass('papone-linked-correction-preserves-activity-and-task');
    pass('papone-correction-recovery-survives-reload');

    const historicalPanel=page.locator(
      '[data-papone-note='+JSON.stringify(originalNote.id)+']');

    await historicalPanel.getByText(
      'Superseded PAPONE version (read only)',{exact:true}).click();

    assert.match(
      await historicalPanel.locator('pre').innerText(),
      /Speech start unresolved/);

    assert.equal(
      await historicalPanel.getByRole('button',{
        name:'Copy unsigned note',exact:true
      }).count(),0);

    assert.equal(
      await page.locator(
        '[id='+JSON.stringify('source-'+originalNote.id)+']'
      ).count(),0);

    pass('papone-superseded-history-read-only');

    await verifyPaponeCopy(correctedNote,paponeAfter);
    pass('papone-corrected-version-copied-unsigned');

    await screenshot('papone-correction-review');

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

  async function paponeSigning() {
    await login(casePath);
    at('reviewed external signing evidence and clipboard');
    const before=await api(coordinatorApi);
    const reviewed=before.paponeSigningReviews.find(r=>r.status==='verified_external_evidence');
    assert.ok(reviewed);
    assert.equal(reviewed.signerId,'OSC-001');
    assert.ok(Date.parse(reviewed.reviewedAt)>=Date.parse(reviewed.signedAt));
    assert.equal(before.paponeSigningReviews.filter(r=>r.eventId===reviewed.eventId).length,2);
    const note=before.history.events.find(e=>e.id===reviewed.eventId);
    assert.ok(note?.papone);
    assert.equal(note.papone.signatureStatus,'unsigned');
    const panel=page.locator('[data-papone-note='+JSON.stringify(note.id)+']');
    await panel.locator('summary').click();
    const text=await panel.locator('pre').innerText();
    for(const value of ['Signature status: verified_external_evidence',
      'Signing time: '+reviewed.signedAt,'Reviewed at: '+reviewed.reviewedAt,
      'Recorded decision: rejected','Recorded decision: verified','not an EISC-created'])
      assert.ok(text.includes(value));
    await context.grantPermissions(['clipboard-read','clipboard-write'],{origin});
    await page.bringToFront();
    await panel.getByRole('button',{name:'Copy reviewed note',exact:true}).click();
    await visible(panel.getByText('Reviewed note copied. No external submission or EISC signature.',{exact:true}));
    const reference=note.papone.content.evidenceEventId;
    const warning=reference && !before.history.events.some(e=>e.id===reference)
      ? '\nSupporting event no longer current; review required.' : '';
    assert.equal(await page.evaluate(()=>navigator.clipboard.readText()),text+warning);
    pass('papone-reviewed-signing-time-and-copy');
    await screenshot('reviewed');
    at('post-signing linked correction');
    const record=page.locator('[id='+JSON.stringify('source-'+note.id)+']');
    await record.getByRole('button',{name:'Correct PAPONE narrative',exact:true}).click();
    await page.locator('#papone-outcome').fill('Synthetic post-signing narrative clarification.');
    await button('Save linked narrative correction').click();
    await visible(button('Acknowledge and return to workspace'));
    await acknowledge();
    const after=await api(coordinatorApi);
    const corrected=after.history.events.find(e=>e.previousEventId===note.id);
    assert.ok(corrected?.papone);
    assert.equal(corrected.papone.signatureStatus,'unsigned');
    assert.equal(corrected.papone.signedAt,null);
    assert.ok(!after.paponeSigningReviews.some(r=>r.eventId===corrected.id));
    assert.deepEqual(after.paponeSigningReviews,before.paponeSigningReviews);
    assert.deepEqual(after.history.tasks,before.history.tasks);
    assert.equal(after.history.events.length,before.history.events.length);
    const earlier=page.locator('[data-papone-note='+JSON.stringify(note.id)+']');
    await earlier.locator('summary').click();
    assert.ok((await earlier.locator('pre').innerText()).includes('Signing time: '+reviewed.signedAt));
    assert.equal(await earlier.getByRole('button',{name:/Copy/}).count(),0);
    const current=page.locator('[data-papone-note='+JSON.stringify(corrected.id)+']');
    await current.locator('summary').click();
    assert.ok((await current.locator('pre').innerText()).includes('Signing time: [Not signed]'));
    await visible(current.getByRole('button',{name:'Copy unsigned note',exact:true}));
    pass('papone-post-signing-correction-is-unsigned');
    pass('papone-historical-reviewed-version-retained');
    await screenshot('corrected');
    await logout();
  }

  async function intakeJourney() {
    const combined = phase.startsWith('intake-combined-');
    const id = combined ? 'R34-AMBIG' : 'R34-UNREVIEWED';
    const path = '/cases/' + id + '/coordinator';
    const endpoint = '/api/workspace/cases/' + id + '/coordinator';
    await login(path);
    at('intake authoritative snapshot and scoped presentation');
    const snapshot = await api(endpoint);
    const panel = page.getByRole('region', { name: 'Intake progress' });
    if (phase === 'intake-reconciliation-revoked') {
      assert.equal(snapshot.intakeActivity, null);
      assert.equal(snapshot.intakeCompletion, null);
      await visible(page.getByText('Referral: 2026-09-06 | Open',{exact:true}));
      assert.equal(await panel.count(), 0);
      pass('revoked-intake-projection-withheld');
      await screenshot('revoked');
      await logout();
      return null;
    }
    await visible(panel);
    const task = kind => snapshot.history.tasks.find(t=>t.kind===kind);
    const status = kind => snapshot.intakeCompletion.find(x=>x.taskId===task(kind).id);
    const row = kind => panel.locator('.commitment-row').filter({
      has: page.getByText(kind==='initial_contact'?'Initial contact':'Initial appointment',{exact:true})
    });
    const contact = task('initial_contact'), appointment = task('initial_appointment');
    assert.ok(contact && appointment);
    assert.equal(snapshot.referralDate,'2026-09-06');
    await visible(panel.getByText('Original referral: 2026-09-06.',{exact:false}));
    for (const kind of ['initial_contact','initial_appointment']) {
      await visible(row(kind));
      assert.ok((await row(kind).innerText()).includes('Original due'));
    }
    if (!combined) {
      const expected = {
        'intake-reconciliation-held': ['reconciliation_required','Historically closed; independent reconciliation required'],
        'intake-reconciliation-rejected': ['reconciliation_rejected','Historical closure retained; corrected evidence rejected'],
        'intake-reconciliation-verified': ['reconciled_historical','Historical closure retained; corrected report independently reconciled'],
        'intake-reconciliation-successor': ['reconciliation_required','Historically closed; independent reconciliation required']
      }[phase];
      assert.ok(expected);
      assert.equal(contact.status,'closed');
      assert.ok(contact.closingEvidenceEventId);
      assert.equal(status('initial_contact').status,expected[0]);
      assert.deepEqual(status('initial_contact').readyEventIds,[]);
      await visible(row('initial_contact').getByText(expected[1],{exact:false}));
      assert.equal(await row('initial_contact').getByRole('button',{name:'Review completion'}).count(),0);
      assert.equal(appointment.status,'closed');
      assert.equal(status('initial_appointment').status,'closed_historical');
      pass('historical-closure-and-current-reconciliation-distinguished');
      await screenshot('reconciliation');
      await logout();
      return null;
    }
    const reports=snapshot.intakeActivity.filter(a=>a.kind.startsWith('reported_'));
    assert.equal(reports.length,2);
    const eventId=reports[0].eventId;
    assert.ok(reports.every(a=>a.eventId===eventId));
    if (phase==='intake-combined-correction') {
      at('browser narrative correction after both closures');
      assert.equal(contact.status,'closed');
      assert.equal(appointment.status,'closed');
      assert.equal(contact.closingEvidenceEventId,eventId);
      assert.equal(appointment.closingEvidenceEventId,eventId);
      assert.equal(status('initial_contact').status,'closed_historical');
      assert.equal(status('initial_appointment').status,'closed_historical');
      const record=page.locator('[id='+JSON.stringify('source-'+eventId)+']');
      await record.getByRole('button',{name:'Correct PAPONE narrative',exact:true}).click();
      await page.locator('#papone-outcome').fill('Synthetic combined intake narrative clarification.');
      await button('Save linked narrative correction').click();
      await acknowledge();
      await visible(panel.getByText('Historically closed; independent reconciliation required',{exact:true}).first());
      const after=await api(endpoint);
      assert.deepEqual(after.history.tasks,snapshot.history.tasks);
      assert.equal(after.history.events.length,snapshot.history.events.length);
      const successor=after.history.events.find(e=>e.previousEventId===eventId);
      assert.ok(successor?.papone);
      for (const t of [contact,appointment]) {
        const item=after.intakeCompletion.find(x=>x.taskId===t.id);
        assert.equal(item.status,'reconciliation_required');
        assert.deepEqual(item.readyEventIds,[]);
      }
      assert.equal(await panel.getByRole('button',{name:'Review completion'}).count(),0);
      pass('browser-correction-preserves-both-closures-and-holds');
      await screenshot('corrected');
      await logout();
      return null;
    }
    const kind=phase==='intake-combined-contact'?'initial_contact':'initial_appointment';
    const other=kind==='initial_contact'?'initial_appointment':'initial_contact';
    assert.equal(status(kind).status,'ready');
    assert.deepEqual(status(kind).readyEventIds,[eventId]);
    assert.equal(status(other).status,kind==='initial_contact'?'review_required':'closed_historical');
    assert.equal(await row(other).getByRole('button',{name:'Review completion'}).count(),0);
    await screenshot('before-closure');
    at('explicit browser milestone closure');
    await row(kind).getByRole('button',{name:'Review completion',exact:true}).click();
    const evidence=page.locator('#closing-evidence');
    await visible(evidence);
    assert.equal(await evidence.locator('option').count(),2);
    await evidence.selectOption(eventId);
    const selected=await api(endpoint);
    assert.deepEqual(selected.history.tasks,snapshot.history.tasks);
    await button('Close task with selected evidence').click();
    await visible(button('Acknowledge and return to workspace'));
    const confirmed=await pending();
    assert.equal(confirmed.state,'confirmed');
    assert.equal(confirmed.expectedVersion,'1');
    assert.equal(confirmed.path,'/api/workspace/cases/'+id+'/tasks/'+encodeURIComponent(task(kind).id)+'/close');
    const requestKey=confirmed.requestKey;
    assert.match(requestKey,/^[0-9a-f-]{36}$/);
    await acknowledge();
    await visible(row(kind).getByText('Historically closed against the retained report',{exact:true}));
    const after=await api(endpoint);
    const closed=after.history.tasks.find(t=>t.id===task(kind).id);
    assert.equal(closed.status,'closed');
    assert.equal(closed.closingEvidenceEventId,eventId);
    assert.equal(closed.dueAt,task(kind).dueAt);
    assert.equal(closed.deadlineBasis,task(kind).deadlineBasis);
    assert.deepEqual(after.history.tasks.find(t=>t.id===task(other).id),task(other));
    assert.deepEqual(after.history.events,snapshot.history.events);
    pass('explicit-browser-closure-and-independent-other-milestone');
    await screenshot('closed');
    await logout();
    return requestKey;
  }

  async function exceptionJourney() {
    const id='R34-AMBIG';
    const path='/cases/'+id+'/coordinator';
    const endpoint='/api/workspace/cases/'+id;
    await login(path);
    const panel=page.getByRole('region',{name:'Referral exceptions'});
    const snapshot=await api(endpoint+'/coordinator');
    if (phase==='exception-revoked') {
      await visible(page.getByText('Referral: 2026-09-06 | Open',{exact:true}));
      assert.equal(await panel.count(),0);
      const deniedResponse=await context.request.get(origin+endpoint+'/referral-exception',{
        headers:{'X-EISC-Request':'browser'},maxRedirects:0
      });
      assert.equal(deniedResponse.status(),403);
      assert.ok(snapshot.history.events.every(e=>e.confirmedFacts.every(f=>
        !f.id.startsWith('referral_exception_') && !f.id.startsWith('referral_consent_effort_'))));
      pass('exception-scope-and-source-withheld');
      await screenshot('revoked'); await logout(); return null;
    }
    await visible(panel);
    const before=await api(endpoint+'/referral-exception');
    assert.equal(before.currentAttention.originalDeadline.due,'2026-10-20');
    await visible(panel.getByText('2026-10-20',{exact:true}));
    if (phase!=='exception-submit') {
      const expected={
        'exception-rejected':['exception_evidence_rejected','Independent reviewer rejected evidence'],
        'exception-verified':['reviewed_barrier_cleared','Clearance evidence independently reviewed'],
        'exception-source-hold':['source_revision_hold','Source corrected — new report and review required']
      }[phase];
      assert.equal(before.currentAttention.status,expected[0]);
      await visible(panel.getByRole('heading',{name:expected[1],exact:true}));
      if (phase!=='exception-source-hold') {
        assert.equal(before.currentAttention.resumeActionRequired,true);
        await visible(panel.getByText('Barrier clearance reported', {exact:false}));
      } else assert.equal(before.currentSourceEvidence,false);
      await panel.getByText('Retained report and independent review history',{exact:true}).click();
      await visible(panel.getByText('Independent review 1:',{exact:false}));
      pass('exception-review-history-and-clock-visible');
      await screenshot('exception-state'); await logout(); return null;
    }
    assert.equal(before.history.length,4);
    await panel.getByRole('button',{name:'Record exception source',exact:true}).click();
    const sf=panel.locator('[data-exception-source-form]');
    await sf.getByLabel('Evidence type').selectOption('exceptional_family_circumstances');
    await sf.getByLabel('Occurrence timestamp with UTC offset').fill('2026-09-13T12:00:00Z');
    await sf.getByLabel('Documented fact').fill('Synthetic browser family barrier evidence.');
    await sf.getByRole('checkbox').check();
    await sf.getByRole('button',{name:'Save exception source',exact:true}).click();
    await acknowledge();
    await visible(panel.getByRole('button',{name:'Record revised exception report',exact:true}));
    const current=await api(endpoint+'/coordinator');
    const source=current.history.events.find(e=>e.confirmedFacts.some(f=>f.text==='Synthetic browser family barrier evidence.'));
    assert.ok(source && source.kind==='written_update');
    await panel.getByRole('button',{name:'Record revised exception report',exact:true}).click();
    const rf=panel.locator('[data-exception-report-form]');
    await rf.getByLabel('Reported reason').selectOption('exceptional_family_circumstances');
    await rf.getByLabel('Exact barrier source').selectOption(source.id);
    await rf.getByLabel('Barrier began on').fill('2026-09-13');
    const selected=rf.locator('fieldset input[type=checkbox]:checked');
    while (await selected.count()>0) await selected.first().uncheck();
    await rf.getByLabel('Separate clearance source, if reported').selectOption('');
    await rf.getByRole('checkbox',{name:'I confirm the report links the exact source evidence.'}).check();
    await rf.getByRole('button',{name:'Save exception report',exact:true}).click();
    await visible(button('Acknowledge and return to workspace'));
    const requestKey=(await pending()).requestKey;
    await acknowledge();
    await visible(panel.getByRole('heading',{name:'Independent review required',exact:true}));
    const after=await api(endpoint+'/referral-exception');
    assert.equal(after.history.length,5);
    assert.equal(after.history.at(-1).report.sourceEvidenceId,source.id);
    assert.equal(after.currentAttention.status,'independent_exception_review_required');
    assert.equal(after.currentAttention.originalDeadline.due,'2026-10-20');
    assert.equal(after.reviews.length,2);
    assert.deepEqual((await api(endpoint+'/coordinator')).history.tasks,snapshot.history.tasks);
    pass('browser-source-and-exception-report-persisted');
    await screenshot('reported'); await logout(); return requestKey;
  }

  async function temporaryCoverage() {
    const id = 'R34-GOOD';
    const apiPath = '/api/workspace/cases/' + id + '/temporary-coverage';
    await login('/queue');
    at('dedicated temporary coverage navigation');
    await page.getByRole('link', { name: 'Temporary coverage', exact: true }).click();
    await visible(page.getByRole('heading', { name: 'Temporary coverage', exact: true }));
    assert.equal(new URL(page.url()).pathname, '/coverage');
    const input = page.getByLabel('Case identifier provided by your supervisor');
    const selectedHeading = page.getByRole('heading', { name: 'Selected tasks', exact: true });
    const deniedText = page.getByText('No current temporary coverage is available for this case.', { exact: true });
    const selected = page.locator('section.panel').filter({ has: selectedHeading });
    assert.equal(await selectedHeading.count(), 0);

    at('unrelated case lookup denied');
    await input.fill('R34-AMBIG');
    await button('Check coverage').click();
    await visible(deniedText);
    assert.equal(await selectedHeading.count(), 0);
    pass('unrelated-coverage-denied');

    at('actual selected task lookup');
    await input.fill(id);
    await button('Check coverage').click();
    await visible(selectedHeading);
    const snapshot = await api(apiPath);
    assert.equal(snapshot.status, 'active_task_coverage');
    assert.equal(snapshot.caseId, id);
    assert.equal(snapshot.tasks.length, 1);
    assert.equal(snapshot.tasks[0].priorOwnerId, 'OSC-001');
    assert.equal(await selected.locator('li').count(), 1);
    await visible(selected.getByText('Task reference: ' + snapshot.tasks[0].taskId, { exact: true }));
    await visible(selected.getByText('Original owner: OSC-001', { exact: true }));
    await visible(selected.getByText('Grant reference: ' + snapshot.proposalId, { exact: true }));
    await visible(selected.getByText(/Original deadline:/));
    await visible(selected.getByText('Deadline basis: ' + snapshot.tasks[0].originalDeadlineBasis, { exact: true }));
    await visible(selected.getByText(/Coverage expires/));
    assert.equal(await page.getByRole('button', { name: /close task|document contact/i }).count(), 0);
    await screenshot('active-selected-task');
    pass('exact-grant-task-deadline-owner-rendered');
    pass('no-ordinary-task-mutation-controls');

    at('delegated activity entry and durable recovery');
    assert.equal(await pending(), null);
    await button('Record delegated activity').click();
    await visible(page.getByText('Delegated activity report', { exact: true }));
    assert.deepEqual(await page.locator('#delegated-activity option').evaluateAll(
      options => options.map(option => option.value)),
      ['contact_attempt','voicemail','written_update']);
    await page.locator('#delegated-activity').selectOption('contact_attempt');
    assert.equal(await page.locator('#delegated-retry').getAttribute('required'), '');
    await page.locator('#delegated-occurred').fill(new Date().toISOString().slice(0,19));
    await page.locator('#delegated-summary').fill('Synthetic interactive delegated attempt.');
    await page.locator('#delegated-next').fill('Retry the contact and report to the primary.');
    await page.locator('#delegated-retry').fill(new Date(Date.now()+86400000).toISOString().slice(0,19));
    await page.route(origin + recoveryPath + '/execute', route => route.abort());
    await button('Submit delegated report').click();
    await visible(button('Execute saved submission'));
    const prepared = await pending();
    assert.equal(prepared.state, 'prepared');
    assert.match(prepared.requestKey, /^[0-9a-f]{32}$/);
    assert.equal(prepared.path, apiPath + '/' + encodeURIComponent(snapshot.proposalId)
      + '/tasks/' + encodeURIComponent(snapshot.tasks[0].taskId) + '/report');
    assert.equal(prepared.expectedVersion, 'new');
    await visible(page.getByRole('heading', { name: 'Submission recovery' }));
    await visible(page.locator('section.evaluation-panel').getByText('Delegated activity report', { exact: true }));
    await screenshot('delegated-report-prepared');
    await page.unroute(origin + recoveryPath + '/execute');
    await page.reload();
    await visible(button('Execute saved submission'));
    assert.equal((await pending()).requestKey, prepared.requestKey);
    pass('delegated-report-prepared-and-reloaded');

    let receipt;
    let deliveries=0;
    await page.route(origin + recoveryPath + '/execute', async route => {
      deliveries++;
      const response = await route.fetch({ maxRedirects: 0, maxRetries: 0 });
      if (response.status() === 200) receipt=await response.json();
      await route.abort();
    });
    await button('Execute saved submission').click();
    await visible(button('Acknowledge and return to workspace'));
    assert.equal(deliveries, 1);
    assert.equal(receipt?.reportId, prepared.requestKey);
    assert.equal(receipt?.proposalId, snapshot.proposalId);
    assert.equal(receipt?.taskId, snapshot.tasks[0].taskId);
    assert.equal(receipt?.status, 'reported_for_primary_review');
    assert.equal((await pending()).requestKey, prepared.requestKey);
    assert.equal((await pending()).state, 'confirmed');
    await visible(page.getByText('The delegated report was recorded for primary coordinator review. This does not close the task.', { exact: true }));
    await screenshot('delegated-report-confirmed-after-response-loss');
    await page.unroute(origin + recoveryPath + '/execute');
    await acknowledge();
    await visible(page.getByText('Delegated report recorded for primary coordinator review. Coverage and task ownership are unchanged.', { exact: true }));
    pass('delegated-report-confirmed-after-response-loss');

    at('ordinary case workspace remains denied');
    await page.goto(origin + '/cases/' + id + '/coordinator');
    await visible(page.getByText('You do not have access to this case.', { exact: true }));
    pass('ordinary-case-workspace-denied');

    await page.getByRole('link', { name: 'Temporary coverage', exact: true }).click();
    await visible(input);
    await input.fill(id);
    await button('Check coverage').click();
    await visible(selectedHeading);
    await button('Record delegated activity').click();
    await visible(page.getByLabel('Activity summary'));
    at('coverage invalidation and same-page refresh');
    await fixtureCheckpoint('revoke-coverage');
    const revoked = page.waitForResponse(response => {
      const url = new URL(response.url());
      return url.origin === origin && url.pathname === apiPath &&
        (response.status() === 401 || response.status() === 403);
    });
    await button('Refresh coverage').click();
    const revokedResponse = await revoked;
    if (revokedResponse.status() === 401) {
      await visible(page.getByLabel('Username', { exact: true }));
    } else {
      await visible(deniedText);
    }
    await selectedHeading.waitFor({ state: 'detached' });
    assert.equal(await page.getByText('Task reference: ' + snapshot.tasks[0].taskId, { exact: true }).count(), 0);
    await screenshot('revoked-no-selected-task');
    pass('live-revocation-and-refresh-removes-disclosed-task');
    assert.equal(await page.getByLabel('Activity summary').count(), 0);
    assert.equal(await button('Record delegated activity').count(), 0);
    pass('revocation-removes-delegated-report-entry');
    return prepared.requestKey;
  }

  async function primaryHandoff() {
    const id='R34-GOOD';
    const inboxPath='/api/workspace/cases/'+id+'/delegated-reports';
    await login('/queue');
    const lateRoute=page.locator('[data-case-id="R34-LATE"][data-coordination-attention="late_referral_review_required"]');
    await visible(lateRoute);
    await lateRoute.getByRole('link',{name:'Open R34-LATE for Review late referral and transition routing'}).click();
    const routing=page.getByRole('region',{name:'Referral routing'});
    await visible(routing);
    await visible(routing.getByText('Original referral: 2026-08-20 | Policy cutoff: 2026-08-19',{exact:true}));
    await visible(routing.getByText(/Late referral — review transition routing/));
    await visible(routing.getByText(/does not authorize notification/));
    pass('late-referral-queue-to-scoped-case-routing');
    await page.goto(origin+'/queue');
    await page.getByRole('link',{name:'Delegated reports',exact:true}).click();
    await visible(page.getByRole('heading',{name:'Delegated reports',exact:true}));
    const input=page.getByLabel('Case identifier',{exact:true});
    await input.fill('R34-AMBIG');
    await button('Find reports').click();
    await visible(page.getByText('No authorized reports for this case.',{exact:true}));
    assert.equal(await page.getByRole('button',{name:/Review report /}).count(),0);
    pass('primary-handoff-authorized-empty-inbox');
    await input.fill('R34-NONEXISTENT');
    await button('Find reports').click();
    await visible(page.getByText('No authorized primary delegated reports are available for this case.',{exact:true}));
    assert.equal(await page.getByRole('heading',{name:'Reports for primary review'}).count(),0);
    await input.fill(id);
    await button('Find reports').click();
    await visible(page.getByRole('heading',{name:'Reports for primary review'}));
    const inbox=await api(inboxPath);
    assert.equal(inbox.caseId,id);
    assert.equal(inbox.reports.length,3);
    assert.equal(inbox.reports[0].activity,'contact_attempt');
    assert.equal(inbox.reports[0].status,'awaiting_primary_review');
    assert.equal(inbox.nextCursor,null);
    assert.deepEqual(Object.keys(inbox.reports[0]).sort(),
      ['activity','occurredAt','reportId','status','taskId'].sort());
    const reportId=inbox.reports[0].reportId;
    await button('Review report '+reportId).click();
    await visible(page.getByText('Synthetic interactive delegated attempt.',{exact:true}));
    await visible(page.getByText('Retry the contact and report to the primary.',{exact:true}));
    await visible(page.getByText(/Original owner: OSC-001/));
    assert.equal(await page.getByRole('button',{name:/close task/i}).count(),0);
    await screenshot('primary-handoff-before');
    pass('primary-handoff-scoped-discovery-and-inspection');
    await page.getByLabel('Disposition',{exact:true}).selectOption('received_for_followup');
    await page.getByLabel('Review finding',{exact:true}).fill('Synthetic rendered primary receipt; task remains open.');
    await page.route(origin+recoveryPath+'/execute',route=>route.abort());
    await button('Record handoff').click();
    await visible(button('Execute saved submission'));
    const prepared=await pending();
    assert.equal(prepared.state,'prepared');
    assert.equal(prepared.path,inboxPath+'/'+reportId+'/handoff');
    await page.unroute(origin+recoveryPath+'/execute');
    await page.reload();
    await visible(button('Execute saved submission'));
    assert.equal((await pending()).requestKey,prepared.requestKey);
    await button('Execute saved submission').click();
    await visible(button('Acknowledge and return to workspace'));
    assert.equal((await pending()).state,'confirmed');
    await acknowledge();
    await visible(page.getByText('Primary handoff recorded. Review the report disposition; the original task is unchanged.',{exact:true}));
    await visible(input);
    await input.fill(id);
    await button('Find reports').click();
    await visible(button('Review report '+reportId));
    await button('Review report '+reportId).click();
    await visible(page.getByText('Received for follow-up — Synthetic rendered primary receipt; task remains open.',{exact:true}));
    assert.equal(await button('Record handoff').count(),0);
    await screenshot('primary-handoff-confirmed');
    pass('primary-handoff-durable-recovery-and-read-only-receipt');
    await visible(page.getByText('Awaiting actual primary follow-up',{exact:true}));
    await visible(page.getByRole('link',{name:'ordinary case workspace',exact:true}));
    await page.getByLabel('Evidence event reference',{exact:true}).fill(reportId);
    await button('Link primary follow-up evidence').click();
    await visible(button('Acknowledge and return to workspace'));
    assert.equal((await pending()).state,'rejected');
    assert.equal((await pending()).path,inboxPath+'/'+reportId+'/followup/link');
    await button('Acknowledge and return to workspace').click();
    await page.getByRole('heading',{name:'Submission recovery'}).waitFor({state:'hidden'});
    assert.equal(await pending(),null);
    await visible(page.getByText('Awaiting actual primary follow-up',{exact:true}));
    await screenshot('primary-followup-evidence-rejected');
    pass('primary-followup-rejects-report-as-actual-evidence');
    await fixtureCheckpoint('revoke-primary-scope');
    await button('Refresh reports').click();
    await visible(page.getByText('No authorized primary delegated reports are available for this case.',{exact:true}));
    assert.equal(await page.getByRole('heading',{name:'Selected delegated report'}).count(),0);
    assert.equal(await page.getByRole('heading',{name:'Reports for primary review'}).count(),0);
    await screenshot('primary-handoff-revoked');
    pass('primary-handoff-revocation-removes-report');
    return reportId;
  }

  async function supervision() {
    const path='/api/workspace/supervision/queue';
    await login('/queue');
    await visible(page.getByRole('heading',{name:'Supervision work queue',exact:true}));
    await visible(page.getByRole('heading',{name:'Case R34-GOOD',exact:true}));
    await visible(page.getByRole('heading',{name:'Case R34-AMBIG',exact:true}));
    await visible(page.getByText('Unassigned primary coordinator',{exact:true}));
    assert.ok(await page.getByText('Overdue',{exact:true}).count()>0);
    const read=await api(path);
    assert.deepEqual(read.cases.map(c=>c.caseId),['R34-AMBIG','R34-GOOD']);
    for (const c of read.cases) {
      assert.deepEqual(Object.keys(c).sort(),['assignmentStatus','caseId','primaryId','referralDate','tasks'].sort());
      for (const t of c.tasks) assert.deepEqual(Object.keys(t).sort(),
        ['blocked','deadlineBasis','dueAt','kind','overdue','recordedOwnerId','taskId'].sort());
    }
    assert.equal(await page.getByRole('button',{name:/close task|assign coordinator/i}).count(),0);
    await screenshot('scoped-attention');
    pass('supervision-scoped-overdue-unassigned');
    await fixtureCheckpoint('revoke-supervision-scope');
    await button('Refresh supervision queue').click();
    await page.getByRole('heading',{name:'Case R34-AMBIG',exact:true}).waitFor({state:'detached'});
    await visible(page.getByRole('heading',{name:'Case R34-GOOD',exact:true}));
    assert.deepEqual((await api(path)).cases.map(c=>c.caseId),['R34-GOOD']);
    await screenshot('revoked-scope');
    pass('supervision-refresh-removes-revoked-case');
  }

  let completedKey=null;
  try {
    await launch();

    if (phase === 'temporary-coverage') {
      completedKey=await temporaryCoverage();
    } else if (phase === 'primary-handoff') {
      completedKey=await primaryHandoff();
    } else if (phase === 'supervision') {
      await supervision();
    } else if (exceptionPhases.includes(phase)) {
      completedKey=await exceptionJourney();
    } else if (intakePhases.includes(phase)) {
      completedKey=await intakeJourney();
    } else if (packetPhases.includes(phase)) {
      await packetDocuments();
    } else if (phase.startsWith('evaluation')) {
      await evaluation();
    } else if (phase === 'billing') {
      await billing();
    } else if (phase === 'billing-correction') {
      await billingCorrection();
    } else if (phase === 'billing-duration-correction') {
      await billingCorrection(true);
    } else if (phase === 'coordinator') {
      await coordinator();
    } else if (phase === 'papone-signing') {
      await paponeSigning();
    } else if (phase === 'recovery-uncertain') {
      await uncertainRecovery();
    } else if (phase === 'security') {
      await security();
    } else if (phase === 'emergency-admin') {
      await emergencyAdmin(false);
    } else if (phase === 'emergency-recipient') {
      await emergencyRecipient();
    } else if (phase === 'emergency-revoke') {
      await emergencyAdmin(true);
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
    return completedKey;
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

    const completedKey=await run(phase, cfg);

    await writeFile(
      result + '.tmp',
      completedKey ? 'PASS\n'+completedKey+'\n' : 'PASS\n',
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

    // Report classifications and source coordinates only.
    // Never print raw exception messages or call logs.
    const message = String(error?.message ?? '');

    const category =
      /strict mode violation/i.test(message)
        ? 'strict-selector-violation'
        : /closed/i.test(message)
          ? 'closed-page-or-context'
          : /intercepts pointer events/i.test(message)
            ? 'pointer-interception'
            : /timeout/i.test(message)
              ? 'timeout'
              : error?.name === 'AssertionError'
                ? 'assertion-failure'
                : 'other-error';

    console.error('ERROR_CATEGORY: ' + category);

    const frames = [
      ...String(error?.stack ?? '').matchAll(
        /journeys\.mjs:(\d+):(\d+)/g
      )
    ];

    for (const frame of frames.slice(0, 5)) {
      console.error(
        'SOURCE_LOCATION: ' + frame[1] + ':' + frame[2]
      );
    }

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
