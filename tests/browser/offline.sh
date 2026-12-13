set -euo pipefail
test "$(ls /sys/class/net | wc -l)" -eq 1
test -d /sys/class/net/lo

npm ci --offline --ignore-scripts --engine-strict --no-audit --no-fund --cache /tools/.npm-cache

node /tools/verify-lock.mjs
node /tools/toolchain-probe.mjs
