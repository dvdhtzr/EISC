# W1 Windows-Only Platform Migration — Implementation Plan

Status: **IMPLEMENTATION STARTED — W1.2 WINDOWS AIR-GAP HARNESS**

## W1.1 — Windows qualification boundary

The first implementation slice establishes a Windows-native qualification
boundary without changing production workflows or deleting retained Linux
evidence.

### Current Linux-dependent boundaries

- `tests/air-gap/run.sh` and `unshare` provide Linux network namespace tests.
- `tests/browser/offline.sh` and `acquire.sh` use POSIX paths and shell tools.
- `tests/browser/journeys.mjs` assumes Linux paths and interface naming.
- Dockerfiles use Linux base images and are not Windows-container manifests.
- CI includes Linux jobs and Linux socket-tracing assumptions.
- Release documentation names shell installers and `.tar.gz` packaging.

### Windows replacement contract

The replacement must run from PowerShell without Bash, WSL, Cygwin or
`unshare`; use Windows loopback and ACL semantics; capture attempted outbound
destinations from the process under test; fail on non-approved destinations;
produce durable machine-readable evidence; and keep AI disabled with synthetic
data only.

### W1.1 exit criteria

- Windows air-gap qualification entry point exists.
- Browser evidence paths and loopback checks are Windows-native.
- Outbound-attempt evidence is captured, not inferred only from configuration.
- Existing Linux qualification remains available as historical evidence until
  the Windows replacement passes.

## Subsequent slices

- W1.2: Windows-native outbound-attempt capture and service topology.
- W1.3: Windows browser and offline toolchain qualification.
- W1.4: Windows persistence and blob-service qualification.
- W1.5: Windows packaging, install, backup/restore and release qualification.
- W1.6: remove superseded Linux-only runtime/test/release components.
