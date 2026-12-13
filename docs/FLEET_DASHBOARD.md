# Fleet Dashboard — 2.5.0

On the machine that owns the server home, open a second terminal and run:

```powershell
winstate fleet dashboard 18872 300 --home C:\WinStateServer
```

Open the complete URL printed by the command in a local browser. Port: 1024–65535; freshness: 10–604800 seconds. This is a separate foreground listener, not a route on fleet serve. Stop it with Ctrl+C. On Windows, HTTP.sys may require an operator-created URL reservation for the chosen port; do not elevate the entire process solely to bypass this.

The random 256-bit capability in the URL fragment is valid only for this process. The browser removes the fragment from the address bar and keeps the token in memory; reopening/reloading requires the original URL. Do not share the URL or capture it in persistent logs. Never expose the dashboard listener via a reverse proxy, port forwarding or a network interface. Browser and local host must be trusted. The UI shell contains no fleet data; API requires the capability, exact loopback Host, same-origin when Origin is supplied, GET only, no CORS, no caching and restrictive CSP. There is no remote administration, user database, SSO or multi-tenant isolation.

The overview shows contact freshness separately from current-revision assessment, not live connectivity or attestation. Search, contact and assessment filters are local. Select a device for up to 100 newest matching active/archived reports; all dates UTC. Refresh is explicit; failed refresh leaves old data visibly marked as not current. Store read conflicts may return 503; retry manually. No writes, remote apply, token management or profile approval controls. The dashboard reads protected local fleet storage and shares its existing per-device locking; global snapshots are not atomic.

Browser layout and Windows HTTP.sys deployment require manual acceptance; CI covers API and security boundaries, not full browser rendering.
