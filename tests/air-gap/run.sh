#!/usr/bin/env bash
# Run only after dependencies have been restored and the solution built.
# A private network namespace has no external interface, for IPv4 and IPv6.
set -euo pipefail
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
trace="$work/network.trace"
# Direct DNS to a documentation-only IP in this isolated namespace. A lookup
# cannot leave the namespace and its attempted send/connect is still observable.
printf 'nameserver 192.0.2.53\noptions attempts:1 timeout:1\n' > "$work/resolv.conf"
sed 's/^hosts:.*/hosts: files dns/' /etc/nsswitch.conf > "$work/nsswitch.conf"
python3 tests/air-gap/check_trace.py --self-test
status=0
sudo --preserve-env=DOTNET_ROOT,DOTNET_ROOT_X64,DOTNET_CLI_TELEMETRY_OPTOUT,DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE,DOTNET_NOLOGO \
  unshare --net --mount --propagation private -- bash -euo pipefail -c '
    ip link set lo up
    # Fail closed if any interface other than loopback is present.
    test "$(ip -o link show | wc -l)" -eq 1
    test -z "$(ip -4 route show default)"
    test -z "$(ip -6 route show default)"
    mount --bind "$4/resolv.conf" /etc/resolv.conf
    mount --bind "$4/nsswitch.conf" /etc/nsswitch.conf
    exec runuser -u "$1" -- /usr/bin/strace -f -qq -s 256 \
      -e trace=connect,sendto,sendmsg,sendmmsg -o "$3" \
      "$2" test src/EI.Tests.Integration/EI.Tests.Integration.csproj \
      -c Release --no-build --no-restore --logger trx
  ' _ "$(id -un)" "$(command -v dotnet)" "$trace" "$work" || status=$?
# Inspect the trace even when the application swallowed a connection error.
# A missing trace, external destination, or failed test causes a failed job.
python3 tests/air-gap/check_trace.py "$trace"
exit "$status"
