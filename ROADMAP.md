# WinState Roadmap

[Home](README.md) · [Documentation](docs/README.md)

WinState provides safe, declarative management of Windows configuration and developer workspaces.

| Version | Focus | Main objectives |
|---|---|---|
| 1.0.1 | Stability and recovery | Transaction regressions, menus, unified versioning, CI, and publishing |
| 1.1.0 | Transaction Engine 2.0 | Shared Workspace/Environment/Apply model, home-directory locking, durable WAL, SHA-256, recovery, resume, and rollback |
| 1.2.0 | Profile Engine 2.0 — implemented | YAML Workspace, modularity, conditional sections, templates, secret references, and lock files |
| 1.3.0 | Forge 2.0 Control Center — implemented | Profiles, Workspace, Drift, transactions, search, and diagnostics |
| 1.4.0 | Windows Settings — implemented | Power plans, font checks, Terminal fragments, network metrics, and WinGet reliability |
| 1.5.0 | Capture & Drift — implemented | Extended YAML capture, observation of declared resources, history, comparison, and reports |
| 1.6.0 | Portable Environment — implemented | Verifiable bundles, profile portability, and offline cache |
| 1.7.0 | Supply Chain Security — implemented | Signatures, SBOMs, provenance verification, path protection, and secret handling |
| 1.8.0 | Policies & Automation — implemented in release branch | Read-only monitoring, bounded in-process scheduling, and allowed actions |
| 1.9.0 | Production Readiness — release branch | Provider SDK v1 contract, structural audit, Windows Server matrix, and load regressions |
| 2.0.0 | Distributed Infrastructure — initial implementation | Loopback server, authorized devices, policy delivery, read-only reports, and audit journal |
| 2.1.0 | Fleet Lifecycle — release branch | Credential rotation/revocation, revisions, inventory, archive, and deployment guide |
| 2.2.0 | Approved Profiles — release branch | Signed device-bound bundles, monotonic revisions, delivery, and staged review |
| 2.3.0 | Agent Operations — release branch | Foreground watch, heartbeat, durable outbox, idempotent receipts, and diagnostics |
| 2.4.0 | Fleet Observability — release branch | Fleet overview, freshness, journal filtering, and Prometheus textfile export |
| 2.5.0 | Fleet Dashboard — release branch | Local read-only web dashboard, search, history, and session capability |
| 2.6.0 | Fleet Deployment | Verifiable deployment configurations, supervision, health diagnostics, and operator runbooks |
| 2.7.0 | Fleet Operations Hardening | Operational regressions, recovery verification, logging, and resource controls |

## Engineering invariants

- Build and review a plan before any mutation.
- Require separate authorization for critical and irreversible operations.
- Create backups before changing resources.
- Verify the resulting state after every operation.
- Report partial rollback honestly.
- Never fabricate resource ownership.
- Prioritize critical defect fixes over new features.
- Preserve existing profiles and persisted data during migrations.
- Block mutations when encountering unsupported formats.
