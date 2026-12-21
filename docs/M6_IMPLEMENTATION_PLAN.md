# M6 — Signed Offline Corpus and Local Drafting

Status: implementation started; AI remains disabled.

## Sequence

1. Verify an offline corpus bundle with a canonical manifest, SHA-256 file
   hashes, an approved ECDSA signature, size limits and path traversal rejection.
2. Install verified corpus files into the native Windows content-addressed
   `corpus` blob bucket and record provenance in the database.
3. Add a local-only Ollama provider behind an explicit feature flag. No cloud
   endpoint, proxy or telemetry path is permitted.
4. Add source-bound model tools, locked prompt/schema validation and
   deterministic blocked-output handling.
5. Qualify AI-OFF, signed-corpus, local-model, provenance and air-gap gates.

## Exit criteria

- Invalid signatures, hashes, manifests, paths and oversized files fail closed.
- Verified bundles are immutable and reproducibly addressable by SHA-256.
- AI remains OFF by default and no model call occurs when disabled.
- Enabled inference accepts only loopback Ollama endpoints and records model
  digest, prompt version and corpus provenance.
