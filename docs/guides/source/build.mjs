// Builds the three PDF guides: node build.mjs [staff buyers reviewers]
import { readFileSync, writeFileSync, rmSync } from 'node:fs';
import { createRequire } from 'node:module';
import { join } from 'node:path';
import { pathToFileURL } from 'node:url';

const here = import.meta.dirname;
const { chromium } = createRequire(join(here, '../../../tests/interactive/harness.mjs'))('playwright-core');
const guides = {
  staff: { name: 'STAFF GUIDE', title: 'EISC staff guide' },
  buyers: { name: 'AGENCY OVERVIEW', title: 'EISC overview for agencies' },
  reviewers: { name: 'REVIEWER GUIDE', title: 'EISC reviewer guide' }
};
const fonts = [['Lora', 'lora-latin-wght-normal', '400 700'], ['DM Sans', 'dm-sans-latin-wght-normal', '100 1000'], ['DM Mono', 'dm-mono-latin-400-normal', '400']]
  .map(([family, file, weight]) => `@font-face{font-family:'${family}';src:url(fonts/${file}.woff2);font-weight:${weight}}`).join('');
const branch = `<svg width="92" height="200" viewBox="0 -4 92 200" fill="none" stroke="#7fb9ab" stroke-width="2"><path d="M10 10V181M10 46C10 72 75 72 75 110V170"/><g fill="#b7ebd9" stroke="none"><circle cx="10" cy="10" r="10"/><circle cx="10" cy="46" r="10"/><circle cx="10" cy="114" r="10"/><circle cx="75" cy="114" r="10"/><circle cx="10" cy="181" r="10"/></g><circle cx="75" cy="181" r="11" stroke="#f5c67f" stroke-width="4"/></svg>`;

const chosen = process.argv.slice(2).filter(item => guides[item]);
const browser = await chromium.launch(process.env.EISC_INTERACTIVE_BROWSER_PATH ? { executablePath: process.env.EISC_INTERACTIVE_BROWSER_PATH } : { channel: 'msedge' });
for (const id of chosen.length ? chosen : Object.keys(guides)) {
  const { name, title } = guides[id];
  const pages = readFileSync(join(here, `${id}.html`), 'utf8').split(/^=== ?(.*)$/m).slice(1);
  const total = String(pages.length / 2).padStart(2, '0');
  let html = '';
  for (let i = 0; i < pages.length; i += 2) {
    const number = String(i / 2 + 1).padStart(2, '0'), [tag, sources] = pages[i].split('|').map(item => item.trim());
    let content = pages[i + 1].replaceAll(/\[\[([^[\]]+)\]\]/g, '<b>$1</b>');
    if (i === 0) { html += `<section class="page cover" id="p01">${content.replace('<branch>', branch)}</section>`; continue; }
    html += `<section class="page" id="p${number}"><div class="inner"><span><b>EISC</b><i>/</i>${name}</span><span class="tag">${tag}</span></div><div class="body">${content}</div>
      ${sources ? `<div class="sources"><b>READ MORE</b>${sources.split(';').map(item => `<span>${item.trim()}</span>`).join('')}</div>` : ''}
      <div class="foot"><span>EISC<i>/</i>New York City<i>/</i>December 2026</span><span><a href="#p02">Reading guide</a><code>${number} / ${total}</code></span></div></section>`;
  }
  const file = join(here, `.${id}.build.html`);
  writeFileSync(file, `<!doctype html><html lang="en"><meta charset="utf-8"><title>${title}</title><style>${fonts}${readFileSync(join(here, 'style.css'), 'utf8')}</style><body>${html}</body></html>`);
  const page = await browser.newPage();
  await page.goto(pathToFileURL(file).href);
  await page.evaluate(() => document.fonts.ready);
  const trouble = await page.evaluate(() => [
    ...[...document.images].filter(image => !image.naturalWidth).map(image => `missing ${image.src}`),
    ...[...document.querySelectorAll('.page:not(.cover)')].flatMap(item => {
      const end = Math.max(...[...item.querySelector('.body').children].map(part => part.getBoundingClientRect().bottom)) - item.getBoundingClientRect().top;
      const limit = (item.querySelector('.sources') ?? item.querySelector('.foot')).getBoundingClientRect().top - item.getBoundingClientRect().top;
      return end > limit - 6 ? [`${item.id} is ${Math.round(end - limit + 6)} px too long`] : limit - end > 230 ? [`note: ${item.id} has ${Math.round(limit - end)} px free`] : [];
    })]);
  if (trouble.length) console.log(id, trouble);
  await page.pdf({ path: join(here, '..', `EISC_${id[0].toUpperCase()}${id.slice(1)}_Guide.pdf`), width: '8.5in', height: '11in', printBackground: true, preferCSSPageSize: true, tagged: true, outline: true });
  await page.close();
  rmSync(file);
  if (trouble.some(item => !item.startsWith('note'))) process.exitCode = 1;
}
await browser.close();
