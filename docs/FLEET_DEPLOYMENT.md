# Fleet Deployment — 2.6.0

Prepare one protected server home and one protected agent home per installation. Register a device with a freshly generated 32-byte random hexadecimal credential, securely deliver the credential to the intended agent, and supply it at runtime as WINSTATE_FLEET_TOKEN. Do not store it in the deployment JSON, task XML, command line or logs. See [Fleet Lifecycle](FLEET_LIFECYCLE.md) for the operator and [Agent Operations](AGENT_OPERATIONS.md) for the agent.

## Configure and verify

```powershell
winstate fleet config-init C:\WinStateAgent\agent.json https://fleet.example/ pc-1 C:\Profiles\workstation.yaml 60 100
winstate fleet config-check C:\WinStateAgent\agent.json --home C:\WinStateAgent
winstate fleet probe C:\WinStateAgent\agent.json
winstate fleet run-config C:\WinStateAgent\agent.json --home C:\WinStateAgent
```

Config-init creates a new file without overwriting. Schema 1 requires exactly schemaVersion, origin, deviceId, profile, intervalSeconds and runs. Duplicate or unknown fields fail closed. Maximum 16 KiB, canonical HTTPS origin (literal 127.0.0.1 HTTP for local testing), absolute local .yaml/.yml path, interval 10–86400 seconds, runs 1–1000. No automatic secret handling, templated command line or external script execution. Protect config/profile/home with OS permissions; configuration is not signed and the profile is not pinned to a signature. Use Approved Profiles for explicit trusted staging.

Config-check validates the local profile without applying it and reports whether a correctly shaped environment credential is present (not whether it is accepted). Exit 0 valid/credential present, 3 invalid profile, 6 missing or malformed credential; unreadable/malformed input fails with 4. Probe performs authenticated GET of current policy, checks schema and digest and prints status/revision; it does not create heartbeat, report or agent queue. HTTPS validation and redirect restrictions are inherited from FleetTransport. Probe is not proof of writable storage or successful observation. Run-config checks the profile then delegates to bounded watch with existing retry/receipt/outbox semantics.

## Windows Task Scheduler

Use an operator-managed scheduled task under the intended non-admin user identity. Install a verified WinState executable in a protected directory and configure a trusted credential provider or launcher under that same identity. The launcher must inject WINSTATE_FLEET_TOKEN only into the child process environment at runtime. Never use a token in the task arguments or a plaintext token file. This release intentionally does not create tasks, install services or provide a credential vault.

In Task Scheduler create a task with "Run only when user is logged on" unless your credential provider supports noninteractive execution, least privilege, explicit working directory, and "Do not start a new instance" if already running. Example action for a trusted launcher that has securely supplied the environment:

Program: C:\WinState\winstate.exe
Arguments: fleet run-config "C:\WinStateAgent\agent.json" --home "C:\WinStateAgent"

A plain Task Scheduler action does not automatically inherit the token from your interactive terminal. Use a securely configured launcher or provider before enabling the task. Test manually under the scheduled identity first. Schedule a bounded run with sufficient time for the configured cycles plus observation and network time; do not assume interval × cycles is a strict upper bound. Treat exit 6/10 as assessment outcomes, 4 as operational failure; review structured output. Avoid overlapping runs. Stop the task before upgrading binaries/configuration. Back up home including pending/retired reports and approval ledger. Configure server and dashboard separately using their documented loopback listeners and protected HTTPS proxy for fleet traffic.

Real Windows task execution, secret-provider integration and remote TLS deployment require operator acceptance; this version includes a runbook, not automatic installation.
