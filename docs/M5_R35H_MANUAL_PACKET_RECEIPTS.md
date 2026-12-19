# M5 R3.5H — Manual Packet Transfer, Return, and Receipt Evidence

R3.5H records the result of a manually performed evaluation-packet transfer or return. Transfer and return are separate immutable receipt kinds. A return is accepted only after a transfer receipt exists.

Each receipt is bound to the exact current verified MDE report, its exact report hash, the current reviewed evaluation-team plan, and a separately supplied external receipt reference and SHA-256 hash. A successor report invalidates the prior receipt in the evaluation workspace.

The offline operator command is `evaluation-packet-receipt`. It requires an explicit `RECORD` confirmation and records evidence only. It does not submit a packet, authorize a signature, infer eligibility, create production authority, or perform an automatic retry.
