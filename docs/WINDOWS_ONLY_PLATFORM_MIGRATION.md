# Windows-Only Platform Migration

Status: **REPLANNED — NATIVE WINDOWS DEPLOYMENT REQUIRED**

The deployment and qualification target is now Windows-only everywhere. Linux
containers, Linux shell harnesses, Linux network namespaces and Linux-specific
CI assumptions are not part of the target platform.

Because the target machine is Windows 10 Home, Docker Windows containers are
unavailable. Docker Linux containers violate the Windows-only requirement, so
the implementation path is now a native Windows rewrite. See
[WINDOWS_NATIVE_REWRITE_PLAN.md](WINDOWS_NATIVE_REWRITE_PLAN.md).

## Scope

1. Replace Linux container assumptions with Windows-compatible services or
   native Windows services for PostgreSQL, blob storage, web, worker and all
   supporting runtime components.
2. Replace `tests/air-gap/run.sh` and `unshare` socket tracing with a
   Windows-native network-isolation and outbound-attempt test.
3. Rewrite the browser harness around Windows paths, permissions, loopback
   semantics and process/network isolation.
4. Remove Linux-only CI jobs, scripts and documentation after their Windows
   replacements are qualified.
5. Requalify the complete air-gap, persistence, browser, security and release
   gates.

## Required sequencing

- Preserve the current qualified implementation and evidence until a Windows
  replacement passes the corresponding gate.
- Do not delete Linux qualification infrastructure before replacement evidence
  exists.
- Keep AI disabled and use synthetic DEMO-001 data throughout migration.
- Do not claim release readiness from the existing Linux-backed evidence after
  the platform target changes; it becomes historical evidence only.

## Exit criteria

- No runtime service depends on a Linux container or Linux-only host facility.
- No required qualification depends on Bash, `unshare`, Linux network names or
  Linux-only filesystem paths.
- Windows-native outbound-attempt detection proves zero non-allowlisted
  destinations.
- Fresh Windows installation, persistence, browser, recovery, billing and
  release tests pass.
- The roadmap, CI and release documentation describe Windows only.

## Current relationship to M5

M5 R3.8 remains locally qualified for the prior synthetic deterministic scope.
M5 R4/R5 and later release claims are superseded by this platform decision for
final-release purposes until the Windows-only migration and requalification
are complete.
