# Approved Profiles — 2.2.0

A publisher explicitly approves a portable source bundle, including the YAML dependency graph and workspace source files. A signed WSA package binds the exact bundle bytes, SHA-256, device ID and positive revision. ECDSA P-256 uses the existing PKCS#8 private PEM / SPKI public PEM formats. The signer is the approver; no separate multi-party workflow is provided. Keep private keys offline and transfer the public key fingerprint through a separate trusted channel.

## Operator workflow

```powershell
winstate bundle pack profile.yaml profile.zip
winstate fleet approve pc-1 1 profile.zip private.pem profile.wsa
winstate fleet publish pc-1 profile.wsa public.pem --home C:\WinStateServer
```

The device must already be registered and not revoked. Start the existing fleet server with the same home. Publish checks the signature and bundle graph and saves a new revision in server home. No remote admin endpoint exists.

## Agent workflow

```powershell
winstate fleet fetch https://fleet.example/ pc-1 public.pem --home C:\WinStateAgent
# Alternatively, after securely transferring the file:
winstate fleet stage pc-1 profile.wsa public.pem --home C:\WinStateAgent
```

Fetch uses the existing device credential and HTTPS rules (literal loopback HTTP for local testing only), no redirects; the server exposes GET /v2/devices/{id}/approved. The public key must be locally trusted; the server cannot select it. Inspect the JSON receipt and review the returned ProfilePath using winstate validate and winstate profile plan before deciding what to do. The command never applies, schedules, executes, or changes the live local profile. Keep the staged graph and the receipt in protected storage; normal apply remains a separate explicit local workflow, not a cryptographically enforced approval gate.

Revision must strictly increase per device, including for identical content. Server and agent maintain independent retained ledgers under their homes. Copying an old package into a new empty home, deleting or rolling back the ledger, or restoring stale backups defeats local anti-rollback; protect and back up the entire home. A device can retain an already fetched package after revocation. No online expiry/revocation of signing keys, threshold approval, hardware attestation, automatic apply or remote commands. Publisher trust is chosen by operator/agent; a changed key is an explicit trust decision. The ZIP is limited to 12 MiB, WSA to 17 MiB; existing uncompressed bundle and file-count limits also apply. The signed package is not encrypted at rest; do not include confidential data or secrets. Staging and publication use same-directory atomic rename under a per-device lock, not a hostile-writer-proof datastore. Concurrent publish/fetch may return a conflict or previous valid revision; retry deliberately. Real remote TLS deployment and Windows client acceptance require separate testing.
