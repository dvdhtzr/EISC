"""Joins cards, films, narration and captions into one video per audience.

python assemble.py <script.json> <audio folder> <recordings folder> <output folder> [video ...]
"""
import json, os, subprocess, sys
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path
import numpy as np, soundfile as sf

script, audio, films, output = map(Path, sys.argv[1:5])
videos = json.load(open(script))
chosen = sys.argv[5:] or list(videos)
sentences = json.load(open(audio / 'sentences.json'))
work = output / 'work'; work.mkdir(parents=True, exist_ok=True)
RATE = 24000
LONGEST = 150

def split(text):
    if len(text) <= LONGEST: return [text]
    middle = len(text) / 2
    marks = [i + 1 for i, c in enumerate(text) if c in ',:' and .25 < i / len(text) < .75] or [i for i, c in enumerate(text) if c == ' ']
    at = min(marks, key=lambda i: abs(i - middle))
    return split(text[:at].strip()) + split(text[at:].strip())

def plan(part):
    name = part.get('card') or part['scene']
    if 'card' in part:
        lines, at = [], .7
        for n in range(len(part['lines'])):
            lines.append(at); at += sentences[f'{name}/{n}'][-1][1] + .45
        return name, lines, at + .5
    film = json.load(open(films / f'{name}.json'))
    return name, film['lines'], film['seconds'] + .3

def captions(part, name, lines, length):
    out = []
    for n, begin in enumerate(lines):
        for start, end, text in sentences[f'{name}/{n}']:
            pieces = split(text); total = sum(map(len, pieces)); at = start
            for piece in pieces:
                stop = at + (end - start) * len(piece) / total
                out.append([begin + at, begin + stop, piece]); at = stop
    # A caption stays until the next one, or for a second after the voice.
    for i, item in enumerate(out):
        item[1] = min(out[i + 1][0] if i + 1 < len(out) else length, item[1] + 1.2)
    return out

def run(*command): subprocess.run(['ffmpeg', '-y', '-loglevel', 'error', *map(str, command)], check=True)

plans, bars = {}, []
for video in chosen:
    for part in videos[video]['parts']:
        name, lines, length = plan(part)
        label = part.get('label', videos[video]['title'])
        shown = captions(part, name, lines, length)
        timeline, at = [], 0.0
        def show(text, until):
            global at
            if until - at < .001: return
            file = f'bar-{len(bars):04d}.png'; bars.append({'file': file, 'label': label, 'text': text})
            timeline.append((file, until - at)); at = until
        for start, end, text in shown: show('', start); show(text, end)
        show('', length)
        plans[name] = (video, part, lines, length, shown, timeline)
json.dump(bars, open(work / 'captions.json', 'w'))
subprocess.run(['node', str(Path(__file__).parent / 'cards.mjs'), str(script), str(work / 'captions.json'), str(work)], check=True)

def build(name):
    video, part, lines, length, _, timeline = plans[name]
    sound = np.zeros(int(length * RATE) + 1, dtype=np.float32)
    for n, begin in enumerate(lines):
        voice, rate = sf.read(audio / f'{name}-{n}.wav', dtype='float32'); assert rate == RATE
        at = int(begin * RATE); sound[at:at + len(voice)] += voice[:len(sound) - at]
    sf.write(work / f'{name}.wav', sound, RATE)
    (work / f'{name}.txt').write_text('ffconcat version 1.0\n' + ''.join(f'file {f}\nduration {d:.4f}\n' for f, d in timeline) + f'file {timeline[-1][0]}\n')
    picture = ['-loop', 1, '-framerate', 30, '-i', work / f'{name}.png'] if 'card' in part else ['-i', films / f'{name}.mp4']
    pale = 'scale=1920:952:out_color_matrix=bt709:out_range=tv,' if 'card' in part else ''
    run(*picture, '-f', 'concat', '-i', work / f'{name}.txt', '-i', work / f'{name}.wav', '-filter_complex',
        f'[0:v]{pale}fps=30,format=yuv420p,tpad=stop_mode=clone:stop_duration=2,setsar=1[a];'
        f'[1:v]scale=1920:128:out_color_matrix=bt709:out_range=tv,fps=30,format=yuv420p,setsar=1[b];[a][b]vstack,fade=in:0:8:color=0x112d3b,fade=out:st={length - .27:.2f}:d=0.27:color=0x112d3b[v]',
        '-map', '[v]', '-map', '2:a', '-t', f'{length:.3f}', '-c:v', 'libx264', '-preset', 'medium', '-crf', 19, '-r', 30, '-threads', 2,
        '-colorspace', 'bt709', '-color_primaries', 'bt709', '-color_trc', 'bt709', '-c:a', 'pcm_s16le', work / f'{name}.mkv')
with ThreadPoolExecutor(2) as pool: list(pool.map(build, plans))

def stamp(seconds, mark=','):
    ms = round(seconds * 1000)
    return f'{ms // 3600000:02d}:{ms // 60000 % 60:02d}:{ms // 1000 % 60:02d}{mark}{ms % 1000:03d}'

for video in chosen:
    names = [name for name, item in plans.items() if item[0] == video]
    (work / f'{video}.txt').write_text('ffconcat version 1.0\n' + ''.join(f'file {n}.mkv\n' for n in names))
    base, srt, chapters = 0.0, [], [';FFMETADATA1', f'title={videos[video]["title"]}', 'comment=Synthetic data only. Synthetic voice.']
    for name in names:
        _, part, _, _, shown, _ = plans[name]
        length = float(subprocess.run(['ffprobe', '-v', 'error', '-show_entries', 'format=duration', '-of', 'csv=p=0', str(work / f'{name}.mkv')], capture_output=True, text=True, check=True).stdout)
        srt += [(base + s, base + e, t) for s, e, t in shown]
        chapters += ['[CHAPTER]', 'TIMEBASE=1/1000', f'START={round(base * 1000)}', f'END={round((base + length) * 1000)}', f'title={part.get("label") or part["title"]}']
        base += length
    (output / f'EISC_{video}.srt').write_text('\n'.join(f'{i}\n{stamp(s)} --> {stamp(e)}\n{t}\n' for i, (s, e, t) in enumerate(srt, 1)), encoding='utf-8')
    (work / f'{video}.meta').write_text('\n'.join(chapters), encoding='utf-8')
    run('-f', 'concat', '-i', work / f'{video}.txt', '-i', work / f'{video}.meta', '-map', '0', '-map_metadata', 1, '-map_chapters', 1,
        '-c:v', 'copy', '-af', 'loudnorm=I=-16:TP=-1.5:LRA=11', '-ar', 48000, '-c:a', 'aac', '-b:a', '128k', '-movflags', '+faststart', output / f'EISC_{video}.mp4')
    print(f'{video}: {base / 60:.1f} minutes, {os.path.getsize(output / f"EISC_{video}.mp4") / 1e6:.0f} MB')
