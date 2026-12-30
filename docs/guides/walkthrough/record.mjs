// Films the walkthroughs: node record.mjs <output folder> [staff buyers reviewers] [--rehearse]
// Needs the built solution and web workspace. Narration is added afterwards by narrate.py and assemble.py.
import { mkdirSync, readFileSync, writeFileSync } from 'node:fs';
import { createRequire } from 'node:module';
import { join, resolve } from 'node:path';
import { assign, hire, openCompany } from './company.mjs';
import { prepare } from './environment.mjs';
import { scenes } from './scenes.mjs';
import { Stage, picture } from './stage.mjs';

process.env.TZ = 'America/New_York';
const videos = JSON.parse(readFileSync(join(import.meta.dirname, 'script.json'), 'utf8'));
const [folder, ...rest] = process.argv.slice(2);
const rehearse = rest.includes('--rehearse');
const chosen = rest.filter(item => videos[item]);
const output = resolve(folder ?? 'recordings');
mkdirSync(output, { recursive: true });

const durations = JSON.parse(readFileSync(join(import.meta.dirname, 'durations.json'), 'utf8'));
const ffmpeg = process.env.EISC_GUIDES_FFMPEG ?? createRequire(import.meta.url)('@ffmpeg-installer/ffmpeg').path;
const failures = [];

for (const video of chosen.length ? chosen : Object.keys(videos)) {
  console.log(`=== ${video} ===`);
  const environment = await prepare(output);
  let company;
  try {
    company = await openCompany({ headless: process.env.EISC_GUIDES_HEADED !== '1', view: picture });
    if (!process.env.EISC_GUIDES_VERSION) process.env.EISC_GUIDES_VERSION = company.run.browser.version();
    const people = { admin: company.admin, ...await hire(company) };
    await assign(company);
    const stage = new Stage({ output, durations, record: !rehearse, ffmpeg });
    for (const person of Object.values(people)) await stage.prepare(person);
    for (const part of videos[video].parts.filter(item => item.scene)) {
      await stage.play(part.scene, s => scenes[part.scene](s, people));
      console.log(`  ok ${part.scene}`);
    }
  } catch (error) {
    failures.push(video);
    console.error(error);
    for (const guest of company?.run.people ?? [])
      await guest.page.screenshot({ path: join(output, `failure-${video}-${guest.label}.png`) }).catch(() => undefined);
  } finally {
    await company?.close().catch(() => undefined);
    environment.stop();
  }
}
writeFileSync(join(output, 'recording.json'), JSON.stringify({ platform: process.platform, browser: process.env.EISC_GUIDES_VERSION, failures }));
console.log(failures.length ? `EISC_WALKTHROUGH_RECORDING_FAILED: ${failures.join(', ')}` : 'EISC_WALKTHROUGH_RECORDING_PASS');
process.exit(failures.length ? 1 : 0);
