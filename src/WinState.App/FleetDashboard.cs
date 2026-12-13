using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace WinState.App;

/// <summary>Local, read-only operator dashboard with a process-lifetime capability.</summary>
public static class FleetDashboard
{
    public static bool Authorized(string? header, string capability)
    {
        if (header is null || !header.StartsWith("Bearer ", StringComparison.Ordinal)) return false;
        var supplied = header[7..];
        if (!FleetStore.ValidToken(supplied) || !FleetStore.ValidToken(capability)) return false;
        return CryptographicOperations.FixedTimeEquals(Convert.FromHexString(supplied), Convert.FromHexString(capability));
    }

    public static bool IsLocalRequest(string? host, string? origin, int port)
    {
        var authority = $"127.0.0.1:{port}";
        return host == authority && (origin is null || origin == "http://" + authority);
    }

    public static async Task ServeAsync(FleetStore store, int port, int freshnessSeconds,
        Action<string> ready, CancellationToken ct)
    {
        if (port is < 1024 or > 65535) throw new ArgumentException("Invalid dashboard port.");
        FleetObservability.ValidateFreshness(freshnessSeconds);
        var capability = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        using var listener = new HttpListener();
        listener.Prefixes.Add($"http://127.0.0.1:{port}/");
        listener.Start();
        try
        {
            ready($"http://127.0.0.1:{port}/#{capability}");
            while (!ct.IsCancellationRequested)
            {
                var context = await listener.GetContextAsync().WaitAsync(ct);
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
                deadline.CancelAfter(TimeSpan.FromSeconds(30));
                try
                {
                    await RespondAsync(store, context, port, freshnessSeconds, capability, deadline.Token);
                }
                catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException)
                { /* Peer disconnected. */ }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                { context.Response.StatusCode = 408; }
                catch (Exception ex) when (ex is ArgumentException or InvalidDataException or JsonException)
                { context.Response.StatusCode = 400; }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
                { context.Response.StatusCode = 503; }
                finally
                {
                    try { context.Response.Close(); }
                    catch (HttpListenerException) { }
                }
            }
        }
        finally { listener.Stop(); }
    }

    private static async Task RespondAsync(FleetStore store, HttpListenerContext context, int port,
        int freshnessSeconds, string capability, CancellationToken ct)
    {
        var request = context.Request;
        var response = context.Response;
        response.Headers["Cache-Control"] = "no-store";
        response.Headers["X-Content-Type-Options"] = "nosniff";
        response.Headers["X-Frame-Options"] = "DENY";
        response.Headers["Referrer-Policy"] = "no-referrer";
        response.Headers["Content-Security-Policy"] =
            "default-src 'none'; script-src 'self'; style-src 'self'; connect-src 'self'; base-uri 'none'; frame-ancestors 'none'; form-action 'none'";
        if (!IsLocalRequest(request.Headers["Host"], request.Headers["Origin"], port))
        { response.StatusCode = 403; return; }
        if (request.HttpMethod != "GET" || request.HasEntityBody)
        { response.StatusCode = 405; return; }
        var path = request.Url?.AbsolutePath;
        if (path is null) { response.StatusCode = 400; return; }
        if (path is "/" or "/dashboard.js" or "/dashboard.css")
        {
            if (request.Url!.Query.Length != 0) { response.StatusCode = 400; return; }
            var (content, mime) = path switch
            {
                "/" => (FleetDashboardAssets.Html, "text/html"),
                "/dashboard.js" => (FleetDashboardAssets.Script, "text/javascript"),
                _ => (FleetDashboardAssets.Css, "text/css")
            };
            await WriteAsync(response, Encoding.UTF8.GetBytes(content), mime + "; charset=utf-8", ct);
            return;
        }

        if (!Authorized(request.Headers["Authorization"], capability))
        { response.StatusCode = 401; return; }
        object payload;
        if (path == "/api/overview" && request.Url!.Query.Length == 0)
            payload = await store.OverviewAsync(freshnessSeconds, ct);
        else if (path == "/api/reports")
        {
            var q = request.QueryString;
            if (q.Count != 3 || q.AllKeys.Any(k => k is not ("device" or "scope" or "status")) ||
                q.AllKeys.Any(k => q.GetValues(k)?.Length != 1) ||
                q["device"] is not string device || !FleetStore.ValidDevice(device) ||
                q["scope"] is not ("active" or "archived") || q["status"] is not string status)
            { response.StatusCode = 400; return; }
            payload = await store.QueryAsync(device, q["scope"] == "archived", status, null, 100, ct);
        }
        else { response.StatusCode = 404; return; }
        await WriteAsync(response, JsonSerializer.SerializeToUtf8Bytes(payload, FleetStore.Json),
            "application/json; charset=utf-8", ct);
    }

    private static async Task WriteAsync(HttpListenerResponse response, byte[] bytes, string mime, CancellationToken ct)
    {
        response.ContentType = mime;
        response.ContentLength64 = bytes.Length;
        await response.OutputStream.WriteAsync(bytes, ct);
    }
}
