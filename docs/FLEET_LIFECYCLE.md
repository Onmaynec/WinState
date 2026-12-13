# Fleet Lifecycle — 2.1.0

The server stores device registrations and reports under its dedicated protected home. Administration is local, not exposed as HTTP endpoints. Use OS permissions to restrict this directory and run only one server per home. Update the server and all agents together: protocol v2 replaces v1, and the reverse proxy must forward /v2/devices/. Existing 2.0 registration and report JSON remain readable; the old assignment is revision 1 until the first mutation. Back up before upgrading. Do not downgrade a mutated home to 2.0.

## Operator commands

Use the server home consistently (examples omit --home). Generate a fresh random 32-byte hex token per device and pass it through WINSTATE_FLEET_TOKEN, never as a CLI argument. Transfer it securely to the agent and remove it from operator environment when finished.

```powershell
winstate fleet devices
winstate fleet status pc-1
winstate fleet assign pc-1 policy.json
winstate fleet revoke pc-1
$env:WINSTATE_FLEET_TOKEN = [Convert]::ToHexString([Security.Cryptography.RandomNumberGenerator]::GetBytes(32))
winstate fleet rotate pc-1
Remove-Item Env:WINSTATE_FLEET_TOKEN
winstate fleet archive pc-1 30
winstate fleet list pc-1 --archived
```

Revoke blocks new policy retrieval and report acceptance. Rotation requires a different credential from the current one and reactivates a revoked device. Always use random new credentials; previous credentials are not retained for reuse detection. Assign increments the revision even for identical policy bytes and does not reactivate a revoked device. Rotation and revocation also increment the revision; agents include it in submissions. No automatic remediation. A report accepted before revocation is retained.

Operations hold a per-device filesystem lock; concurrent operations may return a conflict/error, retry after checking status. Use a local filesystem supporting exclusive locks and same-directory rename. Registration replacement is atomic at the file level; no claim of directory fsync or resilience against hostile local writers. Legacy servers do not honor the lock and must be stopped before migration.

Archive moves reports with server receipt time older than the requested number of days (1–3650) into a separate directory, preserving the report IDs and replay protection. It does not erase records. Limits: 1000 active and 100000 archived reports per device; no automatic deletion. An interruption can leave a partially completed archive; rerun safely. Archive is local maintenance only. Full archive listing can be large; back up the entire protected home, including archive. Never remove archive records while replay protection is required.

## Deployment

Run fleet serve in a dedicated non-admin account where permitted. Bind remains 127.0.0.1. Configure a trusted HTTPS reverse proxy as described in the [2.0 guide](DISTRIBUTED_INFRASTRUCTURE.md), with the v2 route. On agents use a trusted local profile and a protected credential supplied at runtime; schedule fleet report using an OS-managed task under that user's identity. Disable concurrent runs, preserve exit codes and treat 6/10 as assessment outcomes, 4 as failure. Never expose the bearer credential in task arguments or logs. Service installation, secret vault integration, automatic credential rotation, signed remote profiles, retry queue, multi-tenant operation and automatic retention remain outside this release. Client Windows deployment and real TLS are not established by Linux loopback CI.
