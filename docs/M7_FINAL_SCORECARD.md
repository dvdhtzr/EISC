# M7 Audit Export, Retention, and Parent Inspection — Final Scorecard

Status: **Complete** for the deterministic native Windows scope.

| Gate | Result | Evidence |
|---|---|---|
| Native runtime qualification | PASS | `WINDOWS_NATIVE_QUALIFICATION_PASS` |
| Disposable DEMO-001 seed | PASS | `M2_SEED_FACTS_PASS` |
| Deterministic export build | PASS | `M7_EXPORT_BUILD_PASS` |
| Replay/idempotency determinism | PASS | `M7_EXPORT_REPLAY_PASS` |
| Tamper/release blocking | PASS | `M7_EXPORT_TAMPER_BLOCK_PASS` |
| Parent-inspection authorization | PASS | `M7_PARENT_INSPECTION_AUTHORIZATION_PASS` |
| Content-addressed blob integrity | PASS | `M7_EXPORT_BLOB_INTEGRITY_PASS` |
| M6-D regression retained | PASS | `M6D_DETERMINISTIC_POLICY_MATRIX_PASS` |
| Unit regression | PASS | 306 passed, 0 failed |

Since the [reviewer export](M18_REVIEWER_EXPORT.md), unit tests (`AuditExportPacketTests`) and
the `M7_EXPORT_RUNTIME_WRITER_PASS` and `M18_EXPORT_*_PASS` markers replace the five
export markers above, from "Deterministic export build" to "Content-addressed blob
integrity". The packet now holds the case records, so the last paragraph below describes
only the original M7 packet.

## Implemented

- `/exports/audit-packet` now builds deterministic JSONL and manifest content.
- Export bytes are stored in the native `exports` content-addressed blob store.
- Immutable `audit_export_receipt` records provide request idempotency,
  retention deadlines, legal-hold state, and release-block state.
- Export creation emits a transactional audit event.
- Tampered JSONL or manifest content is rejected before release.

AI remains disabled. The packet contains audit attribution and hashes, not case
document contents, prompts, or model responses.
