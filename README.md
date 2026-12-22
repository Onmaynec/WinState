# WinState

![WinState](assets/winstate-logo.webp)

**v2.6.0 — Fleet Deployment** · Safe, declarative management of Windows configuration and developer workspaces as code.

WinState stores the desired state of a computer in a YAML profile, compares it with the observed state, builds an execution plan, and applies changes only after explicit confirmation. Every operation is verified. Reversible operations use checkpoints and recovery.

> WinState is not a full Windows backup solution. Always review plans before applying them, use trusted profiles, and never place secrets in ordinary variables, files, or logs.

## Features

- Unified YAML profile v2 with inheritance, modules, conditional sections, overlays, templates, secret references, and a verifiable lock file.
- User- and machine-level environment variables and individual PATH entries.
- WinGet package management and Windows Optional Features through DISM.
- Allowlisted Registry values, Windows services, startup entries, and scheduled tasks.
- Windows Settings: existing power plans, network adapter metrics, dedicated Terminal profiles, and font-registration checks.
- Workspace Control for Git settings, PowerShell modules, managed files, and directories.
- Signed provenance for official releases, per-architecture CycloneDX SBOMs, and detached ECDSA signatures.
- Verifiable ZIP bundles for YAML sources and an offline artifact cache keyed by SHA-256.
- Read-only configuration capture and drift detection.
- A unified action graph, independent permissions for risky operations, post-operation verification, and transactional rollback.
- Interrupted-transaction recovery, a SHA-256 journal, and inter-process locking.
- Forge 2.0 terminal control center for profiles, workspaces, drift, transactions, search, and diagnostics.
- Local diagnostics, SQLite storage, JSON/Markdown reports, and a secure update mechanism.

## Quick start on Windows

Prebuilt ZIP packages for Windows 10/11 are available from [GitHub Releases](https://github.com/Onmaynec/WinState/releases/latest). The release package does not require the .NET SDK.

1. Download the package for your architecture: `win-x64` or `win-arm64`.
2. Verify the archive's SHA-256 and signed provenance using a trusted GitHub CLI installation before running it. See [Supply Chain Security](docs/SUPPLY_CHAIN_SECURITY.md).
3. Extract the archive to a dedicated directory and open PowerShell there.

```powershell
.\winstate.exe --version
.\winstate.exe doctor
.\winstate.exe
```

Run the application without elevation. Administrator privileges are requested only for specific machine-level operations identified in the plan.

### Build from source

Git and the .NET 8 SDK are required. Ubuntu can build the project, run tests, and use supported cross-platform workflows. Windows system providers require Windows.

```powershell
git clone https://github.com/Onmaynec/WinState.git
cd WinState
dotnet restore
dotnet build -c Release
dotnet test -c Release
dotnet run --project src/WinState.Cli -- --help
```

Examples use `winstate` as the executable name. If it is not on PATH, use `.\winstate.exe` or `dotnet run --project src/WinState.Cli --`.

## Current release line

| Release | Capability | Guide |
|---|---|---|
| 2.6.0 | Fleet Deployment: verifiable agent configuration, read-only probe, bounded execution, scheduler guidance | [Fleet Deployment](docs/FLEET_DEPLOYMENT.md) |
| 2.5.0 | Fleet Dashboard: local read-only web dashboard, device overview, filters, report history, session capability | [Fleet Dashboard](docs/FLEET_DASHBOARD.md) |
| 2.4.0 | Fleet Observability: overview, heartbeat freshness, journal queries, Prometheus metrics | [Fleet Observability](docs/FLEET_OBSERVABILITY.md) |
| 2.3.0 | Agent Operations: bounded watch loop, heartbeat, durable outbox, receipt-checked retries | [Agent Operations](docs/AGENT_OPERATIONS.md) |
| 2.2.0 | Approved Profiles: signed, device-bound YAML bundles and staged review | [Approved Profiles](docs/APPROVED_PROFILES.md) |
| 2.1.0 | Fleet Lifecycle: device assignment, credential rotation/revocation, revisions, archive | [Fleet Lifecycle](docs/FLEET_LIFECYCLE.md) |
| 2.0.0 | Distributed Infrastructure: device registration, policy delivery, read-only reports | [Distributed Infrastructure](docs/DISTRIBUTED_INFRASTRUCTURE.md) |
| 1.9.0 | Production Readiness: provider contract and structural readiness audit | [Production Readiness](docs/PRODUCTION_READINESS.md) |
| 1.8.0 | Policies & Automation: read-only policy checks and bounded monitoring | [Policies & Automation](docs/POLICIES_AUTOMATION.md) |
| 1.7.0 | Supply-chain verification, SBOMs, signatures, secure updater | [Supply Chain Security](docs/SUPPLY_CHAIN_SECURITY.md) |
| 1.6.0 | Portable YAML bundles and offline cache | [Portable Environment](docs/PORTABLE_ENVIRONMENT.md) |
| 1.5.0 | Capture, drift detection, snapshots, and history | [Capture & Drift](docs/CAPTURE_DRIFT.md) |
| 1.4.0 | Windows power, network, Terminal, and font settings | [Windows Settings](docs/WINDOWS_SETTINGS.md) |
| 1.3.0 | Forge 2.0 terminal control center | [Terminal UI](docs/TERMINAL_UI.md) |
| 1.2.0 | Unified YAML profile engine v2 | [Profile Engine 2.0](docs/releases/v1.2.0.md) |
| 1.1.0 | Unified transaction engine and recovery | [Transaction Engine 2.0](docs/releases/v1.1.0.md) |
| 1.0.0 | Workspace Control and recovery | [Workspace Control](docs/WORKSPACE_CONTROL.md) |

## Example: inspect before applying

```powershell
winstate profile inspect profile.yaml
winstate profile lock profile.yaml
winstate profile verify-lock profile.yaml
winstate profile plan profile.yaml
```

Only apply after reviewing the plan:

```powershell
winstate profile apply profile.yaml --yes
```

A lock file records SHA-256 hashes of selected YAML files and resources, layer order, target platform, and public inputs. It is not a digital signature. Secret references verify that environment variables exist without copying their values into resources.

## Windows providers

| Provider | Managed resources |
|---|---|
| `environment` | User/machine environment variables and PATH |
| `packages.winget` | Package installation, upgrade, and removal |
| `windows.features` | Windows Optional Features through DISM |
| `windows.system` | Allowlisted Registry values, services, startup entries, scheduled tasks |
| `windows.settings` | Power plans, network metrics, Terminal profiles, font checks |
| `workspace` | Git settings, PowerShell modules, managed files and directories |

WinGet uses exact package IDs. A new installation may be reversible; upgrades and removals do not promise restoration of the previous package version. DISM uses `/NoRestart`. Elevated and irreversible operations require separate authorization.

## Documentation

- [Documentation index](docs/README.md)
- [Architecture](docs/ARCHITECTURE.md)
- [Security model](docs/SECURITY.md)
- [Provider SDK](docs/PROVIDERS.md)
- [Profile format](docs/PROFILE_FORMAT.md)
- [Configuration](docs/CONFIGURATION.md)
- [Roadmap](ROADMAP.md)
- [Changelog](CHANGELOG.md)
- [Contributing](CONTRIBUTING.md)
- [Security policy](SECURITY.md)

## Project status

WinState is actively developed. Review the [roadmap](ROADMAP.md), [open issues](https://github.com/Onmaynec/WinState/issues), and [releases](https://github.com/Onmaynec/WinState/releases) for current project status.

MIT License — see [LICENSE](LICENSE).
