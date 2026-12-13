# Distributed Infrastructure — initial monitoring plane

> For WinState 2.1+, use [Fleet Lifecycle](FLEET_LIFECYCLE.md): the wire endpoint is /v2/devices/ and the v1 protocol description below is historical. Update server and agents together.

WinState 2.0 provides a foreground server and a one-shot read-only agent in the existing CLI. No Windows service, remote shell, remote apply, or downloaded YAML execution. The operator supplies a trusted local YAML profile; the server assigns only a JSON monitoring policy. The reported compliance is a device claim, not attestation of the actual profile, machine identity or state.

## Local demonstration

Use a dedicated server home protected by OS permissions. On the operator's trusted machine generate a random token in PowerShell:

```powershell
$env:WINSTATE_FLEET_TOKEN = [Convert]::ToHexString([Security.Cryptography.RandomNumberGenerator]::GetBytes(32))
winstate fleet register pc-1 samples/policies/strict.json --home C:\WinStateServer
winstate fleet serve 18871 --home C:\WinStateServer
```

Transfer the token to the authorized device through a secure channel. Do not paste it into command arguments, logs, chat or repository files. In another terminal, with that token in the environment:

```powershell
winstate fleet report http://127.0.0.1:18871/ pc-1 samples/policies/workspace.yaml --home C:\WinStateAgent
winstate fleet list pc-1 --home C:\WinStateServer
```

The sample expects exit code 10 (drift). A report receipt confirms submission; policy exit codes remain unchanged. The server listens on 127.0.0.1 only. For remote operation deploy a trusted reverse proxy on the server with a valid HTTPS certificate, forward only /v1/devices/ to loopback, preserve Authorization, disable body/header logging, enforce request limits, rate limits and deadlines. Use an HTTPS origin with trailing slash on the agent. Never expose plaintext bearer traffic; HTTP is accepted only at literal 127.0.0.1 for local testing. Windows HTTP.sys may require an administrator-created URL reservation; do not run the agent elevated.

## Protocol v1

GET /v1/devices/{device}/policy and POST /v1/devices/{device}/reports use per-device bearer tokens (32 random bytes, hex). Server retains only a SHA-256 credential digest. Policy bytes and their SHA-256 travel over authenticated TLS in remote deployment. Hash validates integrity, not a publisher signature. Client rejects redirects and non-HTTPS remote origins. Reports contain random report ID, policy digest, status and resource counts; no values, names of resources or paths. Server validates identity, digest, count bounds and basic consistency, then creates an append-only JSON journal entry with server receipt time. Duplicate IDs cannot overwrite existing files. Quota: 1000 reports per device, 8 KiB request body, 64 KiB policy; single foreground server per home, not a multi-writer datastore. Use local operator-only list command.

## Operational limits

This is an initial monitoring plane, not a production fleet control plane. No built-in TLS termination, enrolment service, policy revision/reassignment, token rotation/revocation UI, automatic retention, durable agent queue, multi-tenant isolation, service installer, remote profile approval, tamper-evident journal signatures or remote remediation. Stop server and archive its protected home before replacing registrations; avoid concurrent administrative changes. A compromised device can falsify its own report. The server does not authenticate the local YAML graph. The proxy and host must be configured by the operator; remote TLS deployment is not verified by loopback tests. Use only trusted local profiles and protected storage.
