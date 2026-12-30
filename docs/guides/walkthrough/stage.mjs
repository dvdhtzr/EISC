// Plays a scene in the browser and, when recording, films it. Every spoken line
// starts at a noted moment, so that the narration can be laid under the picture.
import { spawnSync } from 'node:child_process';
import { mkdirSync, rmSync, writeFileSync } from 'node:fs';
import { join } from 'node:path';
import { setTimeout as delay } from 'node:timers/promises';

export const picture = { width: 1920, height: 952 };
const zoom = 1.4;

// Runs in the page: larger text, and a pointer that the film can show.
function dress(factor) {
  const apply = () => { if (document.documentElement) document.documentElement.style.zoom = factor; };
  apply();
  document.addEventListener('DOMContentLoaded', apply);
  // A click can lead to a much shorter page, which would leave the camera below its end.
  const follow = () => {
    const parts = [...document.querySelectorAll('main section, main h1, main p, main table')];
    if (window.scrollY > 0 && parts.length && parts.every(part => part.getBoundingClientRect().bottom < 200)) window.scrollTo(0, 0);
  };
  if (!window.guide) new MutationObserver(follow).observe(document, { childList: true, subtree: true });
  const make = (id, style) => {
    let item = document.getElementById(id);
    if (!item) {
      item = document.createElement('div');
      item.id = id;
      item.setAttribute('aria-hidden', 'true');
      Object.assign(item.style, { position: 'fixed', pointerEvents: 'none', zIndex: 2147483647, ...style });
      document.documentElement.append(item);
    }
    return item;
  };
  window.guide = {
    async move(x, y, ms) {
      const pointer = make('guide-pointer', { width: '18px', height: '18px', left: '900px', top: '300px' });
      if (!pointer.firstChild) {
        const svg = document.createElementNS('http://www.w3.org/2000/svg', 'svg');
        svg.setAttribute('viewBox', '0 0 18 18'); svg.setAttribute('width', '18');
        const path = document.createElementNS('http://www.w3.org/2000/svg', 'path');
        path.setAttribute('d', 'M2 1 L2 14.5 L5.6 11.2 L8 16.6 L10.4 15.5 L8 10.3 L13 10 Z');
        path.setAttribute('fill', '#112d3b'); path.setAttribute('stroke', '#fff'); path.setAttribute('stroke-width', '1.2');
        svg.append(path); pointer.append(svg);
        const last = JSON.parse(sessionStorage.getItem('guide-pointer') ?? '[640,300]');
        pointer.style.left = `${last[0]}px`; pointer.style.top = `${last[1]}px`;
      }
      sessionStorage.setItem('guide-pointer', JSON.stringify([x, y]));
      const from = [Number.parseFloat(pointer.style.left), Number.parseFloat(pointer.style.top)];
      const begin = performance.now();
      await new Promise(done => (function step() {
        const t = Math.min(1, ms ? (performance.now() - begin) / ms : 1), e = t * t * (3 - 2 * t);
        pointer.style.left = `${from[0] + (x - from[0]) * e}px`; pointer.style.top = `${from[1] + (y - from[1]) * e}px`;
        if (t < 1) requestAnimationFrame(step); else done();
      })());
    },
    press(x, y) {
      const ring = make('guide-ring', { width: '26px', height: '26px', borderRadius: '50%', border: '3px solid #e8a33d', opacity: 0 });
      ring.style.left = `${x - 16}px`; ring.style.top = `${y - 16}px`;
      ring.animate([{ opacity: 1, transform: 'scale(.4)' }, { opacity: 0, transform: 'scale(1.5)' }], { duration: 450 });
    },
    mark(box) {
      const frame = make('guide-mark', { borderRadius: '8px', boxShadow: '0 0 0 3px #e8a33d', opacity: 0, transition: 'opacity .25s' });
      if (!box) { frame.style.opacity = 0; return; }
      for (const side of ['left', 'top', 'width', 'height']) frame.style[side] = `${box[side]}px`;
      frame.style.opacity = 1;
    }
  };
}

export class Stage {
  constructor({ output, durations, record, ffmpeg = 'ffmpeg' }) {
    Object.assign(this, { output, durations, record, ffmpeg, scenes: [] });
  }

  async prepare(person) {
    await person.context.addInitScript(dress, zoom);
    await person.page.evaluate(dress, zoom);
  }

  async play(id, scene) {
    const film = { frames: [], lines: [] };
    this.film = film;
    this.sceneId = id;
    this.start = Date.now();
    await scene(this);
    await this.cut();
    if (!this.record) return;
    this.encode(id, film);
  }

  // The camera follows one person. Changing the person continues the same film.
  async on(person) {
    await this.cut();
    this.person = person;
    this.page = person.page;
    if (!this.record) return;
    await this.page.bringToFront();
    const film = this.film;
    this.camera = await person.context.newCDPSession(this.page);
    this.camera.on('Page.screencastFrame', ({ data, sessionId, metadata }) => {
      film.frames.push({ at: metadata.timestamp * 1000, data: Buffer.from(data, 'base64') });
      this.camera?.send('Page.screencastFrameAck', { sessionId }).catch(() => undefined);
    });
    await this.camera.send('Page.startScreencast', { format: 'jpeg', quality: 94, maxWidth: picture.width, maxHeight: picture.height });
    if (!film.begun) {
      for (let i = 0; i < 100 && !film.frames.length; i++) await delay(20);
      film.begun = Date.now();
    }
  }

  async cut() {
    if (!this.camera) return;
    const camera = this.camera;
    this.camera = null;
    await camera.send('Page.stopScreencast').catch(() => undefined);
    await camera.detach().catch(() => undefined);
  }

  // Speaks line number n of the scene while the actions happen.
  async line(n, actions) {
    const begin = Date.now();
    this.film.lines[n] = begin - (this.film.begun ?? begin);
    if (actions) await actions();
    const spoken = this.record ? (this.durations[`${this.sceneId}/${n}`] ?? 0) * 1000 : 0;
    await this.wait(spoken + 350 - (Date.now() - begin));
  }

  async wait(ms) { if (this.record && ms > 0) await delay(ms); }

  encode(id, { frames, lines, begun }) {
    const ended = Date.now();
    const folder = join(this.output, `frames-${id}`);
    mkdirSync(folder, { recursive: true });
    const shown = frames.filter((frame, i) => i === frames.length - 1 || frames[i + 1].at - frame.at > 5);
    const list = ['ffconcat version 1.0'];
    shown.forEach((frame, i) => {
      const name = `${String(i).padStart(6, '0')}.jpg`;
      writeFileSync(join(folder, name), frame.data);
      const from = i === 0 ? begun : Math.max(begun, frame.at), to = i + 1 < shown.length ? Math.max(begun, shown[i + 1].at) : ended;
      list.push(`file ${name}`, `duration ${(Math.max(0, to - from) / 1000).toFixed(4)}`);
    });
    list.push(list.at(-2));
    writeFileSync(join(folder, 'list.txt'), list.join('\n'));
    const result = spawnSync(this.ffmpeg, ['-y', '-loglevel', 'error', '-f', 'concat', '-i', 'list.txt', '-vf',
      `scale=${picture.width}:${picture.height}:out_color_matrix=bt709:out_range=tv,fps=30,format=yuv420p`, '-colorspace', 'bt709', '-color_primaries', 'bt709', '-color_trc', 'bt709',
      '-c:v', 'libx264', '-preset', 'veryfast', '-crf', '15', join(this.output, `${id}.mp4`)],
    { cwd: folder, encoding: 'utf8', windowsHide: true });
    if (result.status !== 0) throw new Error(`Encoding ${id} failed: ${result.error ?? result.stderr}`);
    rmSync(folder, { recursive: true });
    this.scenes.push({ id, seconds: (ended - begun) / 1000, frames: shown.length, lines: lines.map(ms => ms / 1000) });
    writeFileSync(join(this.output, `${id}.json`), JSON.stringify(this.scenes.at(-1)));
    console.log(`  filmed ${id}: ${((ended - begun) / 1000).toFixed(1)} s, ${shown.length} pictures`);
  }

  // What a person does. Positions are in page pixels; the pointer lives inside the zoomed page.
  async show(target, { mark = false } = {}) {
    await target.waitFor();
    if (this.record) {
      const moved = await target.evaluate(element => {
        const box = element.getBoundingClientRect(), room = window.innerHeight;
        if (box.top > 60 && box.bottom < room - 30) return false;
        window.guide.mark(null);
        element.scrollIntoView({ behavior: 'smooth', block: box.height > room * .8 ? 'start' : 'center' });
        return true;
      });
      if (moved) await delay(750);
    } else await target.scrollIntoViewIfNeeded();
    if (mark && this.record) {
      const box = await target.boundingBox();
      await this.page.evaluate(([b, z]) => window.guide.mark({ left: b.x / z - 4, top: b.y / z - 4, width: b.width / z + 8, height: b.height / z + 8 }), [box, zoom]);
    }
  }

  async mark(target) { await this.show(target, { mark: true }); }
  async unmark() { if (this.record) await this.page.evaluate(() => window.guide.mark(null)); }

  async point(target) {
    await this.show(target);
    if (!this.record) return;
    const box = await target.boundingBox();
    const at = [(box.x + Math.min(box.width / 2, 140)) / zoom, (box.y + box.height / 2) / zoom];
    await this.page.evaluate(([x, y]) => window.guide.move(x, y, 550), at);
    return at;
  }

  async click(target) {
    const at = await this.point(target);
    if (at) { await this.unmark(); await this.page.evaluate(([x, y]) => window.guide.press(x, y), at); await delay(160); }
    await target.click();
  }

  async type(target, text) {
    await this.click(target);
    if (this.record) await target.pressSequentially(text, { delay: Math.min(45, 2600 / text.length) });
    else await target.fill(text);
  }

  async set(target, value) { await this.point(target); await target.fill(value); await this.wait(250); }
  async choose(target, option) { await this.point(target); await target.selectOption(option); await this.wait(350); }
  async check(target) { await this.click(target); }
}
