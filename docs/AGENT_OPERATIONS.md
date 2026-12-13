# Agent Operations — 2.3.0

Run a bounded read-only monitoring loop in a foreground process under the intended user's account. Supply WINSTATE_FLEET_TOKEN securely at runtime, never in arguments or logs. Server and agent 2.3 are required for watch; existing protocol v2 report/fetch clients remain compatible.

```powershell
winstate fleet watch https://fleet.example/ pc-1 local-profile.yaml 60 100 --home C:\WinStateAgent
winstate fleet agent-status https://fleet.example/ pc-1 --home C:\WinStateAgent
winstate fleet status pc-1 --home C:\WinStateServer
```

Intervals: 10–86400 seconds, cycles: 1–1000. JSON lines contain one outcome per completed cycle; final exit code reflects the last cycle, not an aggregate (0 compliant, 3 invalid, 6 incomplete, 10 violation, 4 delivery failure, 130 cancellation). Transient network/timeouts/HTTP 409/429/5xx are retried on the next scheduled cycle; permanent HTTP errors stop the loop. There is no exponential backoff; choose a reasonable interval. A new observation requires a live heartbeat and current policy; no offline observation using stale cached policy. A pending observation is delivered before a fresh one; at most one observation is queued per origin/device. Only a matching receipt removes it. Exact duplicate submissions return the original receipt without appending another record; a different payload with the same ID is rejected, including archived records. Auth is checked first.

When the server revision advances, a pending old observation is moved into the local retired directory rather than sent as current or deleted. A regressed revision or same revision with different digest fails closed. Retired entries are retained up to 1000, then operator maintenance is needed. A previously accepted old report whose receipt was lost may also be retired; server and local history are not a distributed transaction. Queue files contain only aggregate counts, report ID, policy digest and revision, no token or local profile contents. Protected local storage and an exclusive per-origin/device lock are required. The status command takes that lock and may report a conflict while watch runs. Keep the same home and canonical origin to recover the queue. Do not copy or delete pending files manually while the agent runs.

Server heartbeat timestamp is server receipt time for the current assignment revision only; it becomes unknown after revision changes until the next heartbeat. It is not proof of successful observation, attestation, or current network availability. No automatic apply or remote commands. Use an OS scheduler or service supervisor to repeat the bounded command, with overlapping runs disabled and a trusted HTTPS proxy. No Windows service installer, encrypted credential vault, offline observation, autonomous configuration changes or real deployment verification is included. 
