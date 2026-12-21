# EISC Native Windows Rewrite Plan

Status: **APPROVED DIRECTION — IMPLEMENTATION NOT STARTED**

The deployment target is Windows 10 Home. Docker Windows containers are
unavailable on that edition, and Linux containers violate the Windows-only
requirement. EISC will therefore be deployed as native Windows processes and
services without Docker.

## Target architecture

- `EI.Api`: native .NET 9 process bound to loopback HTTPS.
- `EI.Worker`: native .NET 9 worker process with a controlled lifecycle.
- PostgreSQL: native Windows PostgreSQL service with a least-privilege runtime
  role.
- Blob storage: a Windows-native content-addressed local blob store, or an
  explicitly approved Windows-native blob service, behind the existing blob
  contract.
- React frontend: static files served by `EI.Api`; no Node runtime in
  production.
- Ollama: optional native Windows installation, disabled by default.
- Installation and maintenance: PowerShell install, update, backup, restore,
  health and rollback scripts.

## Rewrite rules

Preserve domain/rules behavior, immutable history, tenant isolation, audit
chain, authorization and AI-OFF behavior. Remove Docker, Compose, Linux base
images, Bash, `unshare`, Linux namespaces and Linux-only release assumptions
from the production path. Keep all qualification data synthetic.

## Sequencing

WN1 native topology; WN2 PostgreSQL provisioning; WN3 blob store; WN4 API and
worker lifecycle; WN5 PowerShell installation/backup/restore; WN6 Windows
air-gap/browser/persistence/release gates; WN7 removal of Docker/Linux
production dependencies.

## Current blocker

Native PostgreSQL and blob-storage choices must be implemented and qualified
before the Docker-backed persistence harness can be replaced.

The first native blob-store implementation is now present in
`EI.Blobs.WindowsFileBlobStore` and is registered by `EI.Api` through
`Blobs:RootPath`. Runtime migration still requires native PostgreSQL
provisioning. The WN2 provisioning entry point is now
`deploy/windows-native/Initialize-EiscPostgres.ps1`. WN6 native runtime,
browser, air-gap and backup evidence has passed. WN7 removal of obsolete
Docker/Linux deployment artifacts is complete; the native Windows path is
release-ready.
