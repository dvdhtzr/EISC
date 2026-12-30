"""Speaks the script offline with the Kokoro voice, one file per line.

python narrate.py <script.json> <audio folder> <kokoro model> <voices file>
Writes <part>-<n>.wav, durations.json for the recording, and sentence times for captions.
"""
import json, re, sys
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path
import numpy as np, onnxruntime as ort, soundfile as sf
from kokoro_onnx import Kokoro

script, folder, model, voices = sys.argv[1:5]
folder = Path(folder); folder.mkdir(parents=True, exist_ok=True)
SPOKEN = {'EISC': 'E I S C', 'EI-Hub': 'E I Hub', 'AI': 'A-I', 'ID': 'I D', 'Maya': 'Myah', 'ProviderSoft': 'Provider Soft'}

def spoken(text):
    for word, sound in SPOKEN.items():
        text = re.sub(rf'\b{word}\b', sound, text)
    return text

def sentences(text):
    return [s for s in re.split(r'(?<=[a-z0-9]{2}[.?!]) (?=[A-Z])', text) if s]

options = ort.SessionOptions(); options.intra_op_num_threads = 1
def voice():
    return Kokoro.from_session(ort.InferenceSession(model, options, providers=['CPUExecutionProvider']), voices)

jobs = [(part.get('card') or part['scene'], n, line) for video in json.load(open(script)).values()
        for part in video['parts'] for n, line in enumerate(part['lines'])]
workers = 4
def work(k):
    speaker, out = voice(), {}
    for part, n, line in jobs[k::workers]:
        pieces, times, at = [], [], 0.0
        for sentence in sentences(line):
            audio, rate = speaker.create(spoken(sentence), voice='af_heart', speed=0.95, lang='en-us')
            loud = np.flatnonzero(np.abs(audio) > .01)
            audio = audio[max(0, loud[0] - 600): loud[-1] + 1800]
            times.append([round(at, 3), round(at + len(audio) / rate, 3), sentence])
            pieces += [audio, np.zeros(int(rate * .28), dtype=audio.dtype)]
            at += len(audio) / rate + .28
        sf.write(folder / f'{part}-{n}.wav', np.concatenate(pieces[:-1]), rate)
        out[f'{part}/{n}'] = times
    return out

times = {}
with ThreadPoolExecutor(workers) as pool:
    for part in pool.map(work, range(workers)):
        times.update(part)
times = {f'{p}/{n}': times[f'{p}/{n}'] for p, n, _ in jobs}
json.dump(times, open(folder / 'sentences.json', 'w'), indent=1)
json.dump({key: value[-1][1] for key, value in times.items()}, open(Path(__file__).parent / 'durations.json', 'w'), indent=1)
print(f'{len(jobs)} lines, {sum(v[-1][1] for v in times.values()) / 60:.1f} minutes')
