import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';

const read = path => JSON.parse(readFileSync(path, 'utf8'));
const manifest = read('/tools/package.json');
const lock = read('/tools/package-lock.json');

for (const [name, version] of Object.entries({
  playwright: '1.65.1',
  lighthouse: '13.8.0'
})) {
  assert.equal(manifest.dependencies[name], version);
  assert.equal(lock.packages[''].dependencies[name], version);
  assert.equal(lock.packages[`node_modules/${name}`].version, version);
  assert.equal(read(`/tools/node_modules/${name}/package.json`).version, version);
}

console.log('M5_EXACT_TOOLCHAIN_VERSIONS_PASS');
