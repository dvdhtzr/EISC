import assert from 'node:assert/strict';
import http from 'node:http';
import { spawn } from 'node:child_process';
import { mkdtemp, rm } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { setTimeout as delay } from 'node:timers/promises';
import { chromium } from 'playwright';
import lighthouse from 'lighthouse';

async function removeProfile(path) {
  for (let attempt = 0; attempt < 10; attempt++) {
    try {
      await rm(path, {
        recursive: true,
        force: true,
        maxRetries: 5,
        retryDelay: 250
      });
      break;
    } catch (error) {
      if (error?.code !== 'EBUSY' || attempt === 9) throw error;
      await delay(250);
    }
  }
}

const server = http.createServer((_request, response) => {
  response.writeHead(200, {
    'content-type': 'text/html; charset=utf-8',
    'cache-control': 'no-store'
  });

  response.end(`<!doctype html>
    <html lang="en">
      <head><title>EISC toolchain probe</title></head>
      <body>
        <main>
          <h1>Offline browser qualification</h1>
          <button id="probe">Verify interaction</button>
          <p id="result" role="status"></p>
          <script>
            document.getElementById('probe').onclick = () => {
              document.getElementById('result').textContent =
                'Interaction verified';
            };
          </script>
        </main>
      </body>
    </html>`);
});

await new Promise(resolve =>
  server.listen(0, '127.0.0.1', resolve));

const origin = `http://127.0.0.1:${server.address().port}`;
const forbidden = [];
let browser;
let chrome;
let profile;

try {
  browser = await chromium.launch({
    headless: true,
    args: ['--disable-dev-shm-usage']
  });

  const context = await browser.newContext();

  await context.route('**/*', async route => {
    const url = new URL(route.request().url());

    if (url.origin !== origin) {
      forbidden.push(url.origin);
      await route.abort();
      return;
    }

    await route.continue();
  });

  const page = await context.newPage();

  await page.goto(origin);
  await page.getByRole('button', {
    name: 'Verify interaction'
  }).click();

  assert.equal(
    await page.getByRole('status').textContent(),
    'Interaction verified'
  );

  assert.equal(forbidden.length, 0);

  await browser.close();
  browser = undefined;

  console.log('M5_PLAYWRIGHT_OFFLINE_TOOLCHAIN_PASS');

  // Independent local Lighthouse execution. This is a
  // toolchain probe, not an EISC application audit.
  profile = await mkdtemp(join(tmpdir(), 'eisc-lighthouse-'));

  chrome = spawn(chromium.executablePath(), [
    '--headless=new',
    '--no-sandbox',
    '--disable-dev-shm-usage',
    '--disable-background-networking',
    '--disable-component-update',
    '--disable-sync',
    '--no-first-run',
    '--remote-debugging-address=127.0.0.1',
    '--remote-debugging-port=9222',
    `--user-data-dir=${profile}`,
    'about:blank'
  ], {
    stdio: 'ignore'
  });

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
    } catch {
      // Chromium may still be starting.
    }

    await delay(250);
  }

  assert.ok(ready, 'Lighthouse Chromium did not start');

  const result = await lighthouse(origin, {
    port: 9222,
    output: 'json',
    logLevel: 'error',
    onlyCategories: ['accessibility', 'best-practices']
  });

  assert.ok(result?.lhr);
  assert.ok(!result.lhr.runtimeError);
  assert.ok(Number.isFinite(
    result.lhr.categories.accessibility.score
  ));

  console.log('M5_LIGHTHOUSE_OFFLINE_TOOLCHAIN_PASS');
} finally {
  if (browser) await browser.close();

  if (chrome && chrome.exitCode === null) {
    chrome.kill('SIGTERM');

    for (let i = 0; i < 20 && chrome.exitCode === null; i++) {
      await delay(100);
    }

    if (chrome.exitCode === null) {
      chrome.kill('SIGKILL');
    }
  }

  if (profile) {
    await removeProfile(profile);
  }

  await new Promise(resolve => server.close(resolve));
}
