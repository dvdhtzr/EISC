// Draws the still pages and the caption bar: node cards.mjs <script.json> <captions.json> <output>
import { mkdirSync, readFileSync } from 'node:fs';
import { createRequire } from 'node:module';
import { join } from 'node:path';

const { chromium } = createRequire(join(import.meta.dirname, '../../../tests/interactive/harness.mjs'))('playwright-core');
const [script, captions, output] = process.argv.slice(2);
mkdirSync(output, { recursive: true });
const font = name => `url(data:font/woff2;base64,${readFileSync(join(import.meta.dirname, '../source/fonts', name)).toString('base64')})`;
const style = `<style>
@font-face{font-family:Lora;src:${font('lora-latin-wght-normal.woff2')};font-weight:400 700}
@font-face{font-family:'DM Sans';src:${font('dm-sans-latin-wght-normal.woff2')};font-weight:100 1000}
*{box-sizing:border-box;margin:0} body{width:1920px;font-family:'DM Sans';color:#fff;background:#112d3b}
.card{height:952px;padding:110px 150px;position:relative;background:#112d3b}
.eyebrow{color:#b7ebd9;font-weight:700;font-size:26px;letter-spacing:.02em;display:flex;align-items:center;gap:30px}
.eyebrow:before{content:'';width:76px;height:12px;background:#b7ebd9}
h1{font:700 84px/1.14 Lora;margin-top:120px;max-width:1240px}
.sub{color:#b7ebd9;font-size:36px;line-height:1.4;margin-top:48px;max-width:1080px}
ul{list-style:none;padding:0;margin-top:56px} li{font-size:36px;line-height:1.3;padding:17px 0 17px 58px;position:relative;color:#eaf6f1}
li:before{content:'';position:absolute;left:0;top:29px;width:20px;height:20px;border-radius:50%;background:#b7ebd9}
li:last-child:before{background:none;border:5px solid #f5c67f;width:24px;height:24px;left:-2px;top:27px}
.points h1{font-size:68px;margin-top:70px} svg{position:absolute;right:170px;top:290px}
.foot{position:absolute;left:150px;bottom:60px;font-size:24px;color:#8fb3b0}
.bar{height:128px;background:#112d3b;border-top:4px solid #075f59;padding:0 60px;display:grid;grid-template-columns:270px 1fr;gap:40px;align-items:center}
.label{color:#b7ebd9;font-weight:700;font-size:21px;line-height:1.3} .caption{font-size:32px;line-height:1.3;color:#fff}
</style>`;
const branch = `<svg width="190" height="420" viewBox="0 -4 92 200" fill="none" stroke="#7fb9ab" stroke-width="2"><path d="M10 10V181M10 46C10 72 75 72 75 110V170"/>
<g fill="#b7ebd9" stroke="none"><circle cx="10" cy="10" r="10"/><circle cx="10" cy="46" r="10"/><circle cx="10" cy="114" r="10"/><circle cx="75" cy="114" r="10"/><circle cx="10" cy="181" r="10"/></g><circle cx="75" cy="181" r="11" fill="#112d3b" stroke="#f5c67f" stroke-width="4"/></svg>`;
const safe = text => text.replaceAll('&', '&amp;').replaceAll('<', '&lt;');

const browser = await chromium.launch(process.env.EISC_INTERACTIVE_BROWSER_PATH ? { executablePath: process.env.EISC_INTERACTIVE_BROWSER_PATH } : { channel: 'msedge' });
const page = await browser.newPage({ viewport: { width: 1920, height: 1080 } });
for (const { parts } of Object.values(JSON.parse(readFileSync(script, 'utf8')))) for (const part of parts.filter(item => item.card)) {
  await page.setContent(`${style}<div class="card ${part.points ? 'points' : ''}"><div class="eyebrow">${safe(part.eyebrow)}</div><h1>${safe(part.title)}</h1>
    ${part.points ? `<ul>${part.points.map(item => `<li>${safe(item)}</li>`).join('')}</ul>` : `<div class="sub">${safe(part.sub)}</div>${branch}`}
    <div class="foot">EISC &nbsp; / &nbsp; Synthetic data only</div></div>`);
  await page.evaluate(() => document.fonts.ready);
  await page.locator('.card').screenshot({ path: join(output, `${part.card}.png`) });
}
await page.setContent(`${style}<div class="bar"><div class="label"></div><div class="caption"></div></div>`);
await page.evaluate(() => document.fonts.ready);
for (const { file, label, text } of JSON.parse(readFileSync(captions, 'utf8'))) {
  const high = await page.evaluate(([l, t]) => { document.querySelector('.label').textContent = l; const c = document.querySelector('.caption'); c.textContent = t; return c.offsetHeight; }, [label, text]);
  if (high > 90) throw new Error(`Caption too long: ${text}`);
  await page.locator('.bar').screenshot({ path: join(output, file) });
}
await browser.close();
