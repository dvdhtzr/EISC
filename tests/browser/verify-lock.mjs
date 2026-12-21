import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';

const read = path => JSON.parse(readFileSync(path, 'utf8'));
const root = dirname(fileURLToPath(import.meta.url));
const manifest = read(join(root, 'package.json'));
const lock = read(join(root, 'package-lock.json'));

for (const [name, version] of Object.entries({
  playwright: '1.65.1',
  lighthouse: '13.8.0'
})) {
  assert.equal(manifest.dependencies[name], version);
  assert.equal(lock.packages[''].dependencies[name], version);
  assert.equal(lock.packages[`node_modules/${name}`].version, version);
  assert.equal(read(join(root, 'node_modules', name, 'package.json')).version, version);
}

console.log('M5_EXACT_TOOLCHAIN_VERSIONS_PASS');
