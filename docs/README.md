# WinState Documentation

![WinState](../assets/winstate-logo.webp)

**v2.6.0 — Fleet Deployment** · User and developer reference.

[Project home](../README.md) · [Releases](https://github.com/Onmaynec/WinState/releases) · [Roadmap](../ROADMAP.md)

Start by running diagnostics and validating a YAML profile. Review the execution plan before applying it. Use the transaction journal when investigating or recovering an interrupted operation.

## Getting started

| Guide | Contents |
|---|---|
| [Quick start](../README.md#quick-start-on-windows) | Release packages, source builds, and diagnostics |
| [Profile format](PROFILE_FORMAT.md) | YAML, metadata, settings, variables, and resources |
| [Profile Engine](PROFILE_ENGINE.md) | Inheritance, variable resolution, and normalization |
| [Profile Engine 2.0](releases/v1.2.0.md) | Modules, overlays, Workspace, lock files, and secret references |
| [Forge 2.0](TERMINAL_UI.md) | Unified terminal interface, search, and plan confirmation |
| [Configuration](CONFIGURATION.md) | Paths, operating modes, and WinState settings |

## Resource management

| Guide | Contents |
|---|---|
| [Environment Provider](ENVIRONMENT_PROVIDER.md) | User/machine variables and PATH |
| [Packages & Windows Features](PACKAGES_FEATURES.md) | WinGet, DISM, and rollback boundaries |
| [Windows Settings](WINDOWS_SETTINGS.md) | Power, adapter metrics, Terminal, and fonts |
| [Windows System Control](SYSTEM_CONTROL.md) | Registry, services, startup, and scheduled tasks |
| [Workspace Control](WORKSPACE_CONTROL.md) | Git, PowerShell modules, files, directories, and ownership |
| [Portable Environment](PORTABLE_ENVIRONMENT.md) | Verifiable bundles and offline cache |
| [Capture & Drift](CAPTURE_DRIFT.md) | Snapshots, drift detection, and reports |
| [Policies & Automation](POLICIES_AUTOMATION.md) | Policies, monitoring, and compliance codes |

## Apply, recovery, and security

- [Unified Apply Engine](APPLY_ENGINE.md) — execution graph, risk policies, verification, and rollback.
- [Transaction Engine 2.0](releases/v1.1.0.md) — journal, locking, recovery, resume, and rollback.
- [SQLite Storage](STORAGE.md) — migrations and operation history.
- [Automatic Updates](AUTO_UPDATE.md) — package verification and installation recovery.
- [Compatibility & Migrations](MIGRATION_POLICY.md) — persisted-data versioning.
- [Supply Chain Security](SUPPLY_CHAIN_SECURITY.md) — signed provenance, SBOMs, signatures, and secure updater.
- [Security Model](SECURITY.md) — security boundaries, secrets, and authorization.

## Interface and development

- [Terminal UI](TERMINAL_UI.md) — navigation, demo mode, and interface boundaries.
- [Cyber Nexus & Control Center](CYBER_CONTROL_CENTER.md) — legacy interface and its evolution.
- [Architecture](ARCHITECTURE.md) — modules, dependencies, and invariants.
- [Fleet Deployment](FLEET_DEPLOYMENT.md) — agent configuration, diagnostics, bounded execution, and scheduling.
- [Fleet Dashboard](FLEET_DASHBOARD.md) — local operator dashboard.
- [Fleet Observability](FLEET_OBSERVABILITY.md) — summaries, queries, and metrics.
- [Agent Operations](AGENT_OPERATIONS.md) — heartbeat, monitoring, and reliable delivery.
- [Approved Profiles](APPROVED_PROFILES.md) — signed bundles and secure delivery.
- [Fleet Lifecycle](FLEET_LIFECYCLE.md) — revisions, credentials, archive, and operations.
- [Distributed Infrastructure](DISTRIBUTED_INFRASTRUCTURE.md) — device registration, monitoring, and reporting.
- [Production Readiness](PRODUCTION_READINESS.md) — audits, exit codes, and acceptance matrix.
- [Provider Contracts](PROVIDERS.md) — implementing new resource providers.
- [Implementation Plan](IMPLEMENTATION_PLAN.md) — completed stages and future development.
- [Contributing](../CONTRIBUTING.md) — contribution and testing requirements.

## Release history

| Version | Guide |
|---|---|
| 2.6.0 | [Fleet Deployment](releases/v2.6.0.md) |
| 2.5.0 | [Fleet Dashboard](releases/v2.5.0.md) |
| 2.4.0 | [Fleet Observability](releases/v2.4.0.md) |
| 2.3.0 | [Agent Operations](releases/v2.3.0.md) |
| 2.2.0 | [Approved Profiles](releases/v2.2.0.md) |
| 2.1.0 | [Fleet Lifecycle](releases/v2.1.0.md) |
| 2.0.0 | [Distributed Infrastructure](releases/v2.0.0.md) |
| 1.9.0 | [Production Readiness](releases/v1.9.0.md) |
| 1.8.0 | [Policies & Automation](releases/v1.8.0.md) |
| 1.7.0 | [Supply Chain Security](releases/v1.7.0.md) |
| 1.6.0 | [Portable Environment](releases/v1.6.0.md) |
| 1.5.0 | [Capture & Drift](releases/v1.5.0.md) |
| 1.4.0 | [Windows Settings](releases/v1.4.0.md) |
| 1.3.0 | [Forge 2.0](releases/v1.3.0.md) |
| 1.2.0 | [Profile Engine 2.0](releases/v1.2.0.md) |
| 1.1.0 | [Transaction Engine 2.0](releases/v1.1.0.md) |
| 1.0.1 | [Stability & Recovery](releases/v1.0.1.md) |
| 1.0.0 | [Workspace Control & Recovery](releases/v1.0.0.md) |
| 0.9.0 | [Capture & Drift](releases/v0.9.0.md) |

The complete change history is available in [CHANGELOG.md](../CHANGELOG.md).
