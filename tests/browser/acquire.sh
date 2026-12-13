set -euo pipefail
cp /evidence/package.json /tools/
cp /evidence/toolchain-probe.mjs /tools/
cp /evidence/verify-lock.mjs /tools/

if test -f /evidence/package-lock.json; then
  cp /evidence/package-lock.json /tools/
  npm ci --ignore-scripts --engine-strict --no-audit --no-fund --cache /tools/.npm-cache
else
  npm install --ignore-scripts --engine-strict --no-audit --no-fund --cache /tools/.npm-cache
fi

node /tools/verify-lock.mjs
cp /tools/package-lock.json /evidence/
