"""Reject external IPv4/IPv6 socket destinations in the isolated test trace."""
import ipaddress
import re
import sys
from pathlib import Path

FAMILY = re.compile(r"\bsa_family=AF_INET6?\b")
ADDRESS = re.compile(r'inet_addr\("([^"]+)"\)|inet_pton\(AF_INET6, "([^"]+)"')


def violations(lines):
    for line in lines:
        families = FAMILY.findall(line)
        if not families:
            continue
        matches = ADDRESS.findall(line)
        if len(matches) != len(families):
            yield f"Unrecognized Internet socket destination: {line.strip()}"
            continue
        for v4, v6 in matches:
            address = ipaddress.ip_address(v4 or v6)
            mapped = getattr(address, "ipv4_mapped", None)
            if not (address.is_loopback or (mapped and mapped.is_loopback)):
                yield f"Non-loopback destination {address}: {line.strip()}"


def self_test():
    local = 'connect(5, {sa_family=AF_INET, sin_addr=inet_addr("127.0.0.1")}, 16) = 0'
    local6 = 'connect(5, {sa_family=AF_INET6, sin6_addr=inet_pton(AF_INET6, "::1", &sin6_addr)}, 28) = 0'
    external = 'connect(5, {sa_family=AF_INET, sin_addr=inet_addr("192.0.2.53")}, 16) = -1 ENETUNREACH'
    external6 = 'sendto(5, "x", 1, 0, {sa_family=AF_INET6, sin6_addr=inet_pton(AF_INET6, "2001:db8::1", &sin6_addr)}, 28) = -1 ENETUNREACH'
    mapped = 'connect(5, {sa_family=AF_INET6, sin6_addr=inet_pton(AF_INET6, "::ffff:127.0.0.1", &sin6_addr)}, 28) = 0'
    malformed = 'connect(5, {sa_family=AF_INET, sin_addr=UNKNOWN}, 16) = -1 EINVAL'
    assert not list(violations([local, local6, mapped]))
    assert len(list(violations([external, external6, malformed]))) == 3
    print("Air-gap trace detector self-test passed (synthetic traces only).")


if __name__ == "__main__":
    if len(sys.argv) != 2:
        raise SystemExit("Usage: check_trace.py TRACE | --self-test")
    if sys.argv[1] == "--self-test":
        self_test()
    else:
        trace = Path(sys.argv[1])
        if not trace.is_file() or trace.stat().st_size == 0:
            raise SystemExit("Missing or empty socket trace; air-gap check failed.")
        with trace.open(encoding="utf-8", errors="replace") as stream:
            found = list(violations(stream))
        if found:
            print("\n".join(found), file=sys.stderr)
            raise SystemExit("Air-gap check failed: external or unknown socket destination.")
        print("Air-gap socket trace contains no non-loopback destinations.")
