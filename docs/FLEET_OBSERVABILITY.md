# Fleet Observability — 2.4.0

Local operator commands; use the protected server home. No new network endpoint or external dependency.

```powershell
winstate fleet overview 300 --home C:\WinStateServer
winstate fleet query pc-1 active violation 50 24 --home C:\WinStateServer
winstate fleet query pc-1 archived all 100 0 --home C:\WinStateServer
winstate fleet metrics 300 --home C:\WinStateServer
```

Freshness is 10–604800 seconds. Contact is recent/stale/unknown/revoked based on the current-revision heartbeat (server receipt time). It is not proof of live connectivity. Assessment is independently evaluated from the newest active report matching the current revision and policy digest; only fresh evidence counts. Missing, stale, future-dated, archived-only or revoked evidence is unknown. A recent heartbeat does not imply compliance. Overview includes at most 1000 devices, each protected by its own lock; the fleet snapshot is not globally atomic. Read failures abort instead of silently reporting partial success. Journal counts include historical entries; assessment excludes archive by design. Query accepts active or archived, all/compliant/violation/incomplete/invalid, 1–1000 results, and lookback 0 (unbounded) or 1–87600 hours. It reads at most the configured journal quota and returns newest first with deterministic report-ID tie break. Archived queries can be expensive. 

Metrics are aggregate Prometheus text exposition gauges with fixed status labels, no device names, credentials or profile contents. Export into a protected node_exporter textfile directory with an atomic rename; for example on PowerShell 7:

```powershell
$lines = winstate fleet metrics 300 --home C:\WinStateServer
if ($LASTEXITCODE -ne 0) { throw 'Fleet collection failed' }
$dir = 'C:\metrics'
$tmp = Join-Path $dir 'winstate.prom.tmp'
[IO.File]::WriteAllLines($tmp, [string[]]$lines, [Text.UTF8Encoding]::new($false))
[IO.File]::Move($tmp, (Join-Path $dir 'winstate.prom'), $true)
```

Configure the external collector separately. Alert on age of winstate_fleet_snapshot_timestamp_seconds as well as stale/unknown counts, since a failed export can leave an older file in place. No HTTP scrape endpoint, alerting daemon, Prometheus installation, per-device metric labels or web dashboard in this release. Real deployment is not established by unit and loopback tests.
