using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace WinState.App;

/// <summary>Single-process loopback server. Remote access requires an operator-configured HTTPS proxy.</summary>
public static class FleetTransport
{
    public static async Task ServeAsync(FleetStore store, int port, CancellationToken token)
    {
        if (port is < 1024 or > 65535) throw new ArgumentException("Invalid port.");
        using var listener = new HttpListener();
        listener.Prefixes.Add($"http://127.0.0.1:{port}/");
        listener.Start();
        try
        {
            while (!token.IsCancellationRequested)
            {
                var context = await listener.GetContextAsync().WaitAsync(token);
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
                deadline.CancelAfter(TimeSpan.FromSeconds(15));
                try { await RespondAsync(store, context, deadline.Token); }
                catch (UnauthorizedAccessException) { context.Response.StatusCode = 401; }
                catch (Exception ex) when (ex is ArgumentException or InvalidDataException or JsonException)
                { context.Response.StatusCode = 400; }
                catch (HttpListenerException) { /* Disconnected peer. */ }
                catch (IOException) { context.Response.StatusCode = 409; }
                catch (InvalidOperationException) { context.Response.StatusCode = 409; }
                catch (OperationCanceledException) when (!token.IsCancellationRequested)
                { context.Response.StatusCode = 408; }
                finally
                {
                    try { context.Response.Close(); }
                    catch (HttpListenerException) { /* Disconnected peer. */ }
                }
            }
        }
        finally { listener.Stop(); }
    }

    private static async Task RespondAsync(FleetStore store, HttpListenerContext context, CancellationToken ct)
    {
        var request = context.Request;
        var parts = request.Url?.AbsolutePath.Split('/');
        if (parts is not { Length: 5 } || parts[1] != "v2" || parts[2] != "devices" ||
            !FleetStore.ValidDevice(parts[3]) || request.Url?.Query.Length != 0)
        { context.Response.StatusCode = 404; return; }
        var device = parts[3];
        var auth = request.Headers["Authorization"];
        if (auth is null || !auth.StartsWith("Bearer ", StringComparison.Ordinal) || !FleetStore.ValidToken(auth[7..]))
            throw new UnauthorizedAccessException();
        var credential = auth[7..];
        object result;
        if (request.HttpMethod == "GET" && parts[4] == "policy")
            result = await store.GetAssignmentAsync(device, credential, ct);
        else if (request.HttpMethod == "POST" && parts[4] == "heartbeat")
        {
            if (request.HasEntityBody) { context.Response.StatusCode = 400; return; }
            result = await store.HeartbeatAsync(device, credential, ct);
        }
        else if (request.HttpMethod == "GET" && parts[4] == "approved")
        {
            _ = await store.GetAssignmentAsync(device, credential, ct);
            byte[] package;
            try { package = await ApprovedProfiles.GetLatestAsync(store.ApprovalRoot, device, ct); }
            catch (FileNotFoundException) { context.Response.StatusCode = 404; return; }
            _ = await store.GetAssignmentAsync(device, credential, ct);
            context.Response.ContentType = "application/octet-stream";
            context.Response.Headers["Cache-Control"] = "no-store";
            context.Response.ContentLength64 = package.Length;
            await context.Response.OutputStream.WriteAsync(package, ct);
            return;
        }
        else if (request.HttpMethod == "POST" && parts[4] == "reports")
        {
            // Authenticate before reading a body. Chunked or oversized bodies are not supported.
            _ = await store.GetAssignmentAsync(device, credential, ct);
            if (request.ContentLength64 is <= 0 or > FleetStore.MaxSubmissionBytes)
            { context.Response.StatusCode = 413; return; }
            var body = new byte[(int)request.ContentLength64];
            await request.InputStream.ReadExactlyAsync(body, ct);
            using var doc = JsonDocument.Parse(body);
            var expected = new HashSet<string>(["schemaVersion", "reportId", "policySha256", "status",
                "matched", "drift", "blocked", "unknown", "revision"], StringComparer.Ordinal);
            if (doc.RootElement.ValueKind != JsonValueKind.Object ||
                doc.RootElement.EnumerateObject().Any(p => !expected.Remove(p.Name)) || expected.Count != 0)
                throw new InvalidDataException("Invalid report fields.");
            var submission = doc.RootElement.Deserialize<FleetSubmission>(FleetStore.Json)
                ?? throw new InvalidDataException("Missing report.");
            result = await store.AcceptAsync(device, credential, submission, ct);
        }
        else { context.Response.StatusCode = 404; return; }
        var bytes = JsonSerializer.SerializeToUtf8Bytes(result, FleetStore.Json);
        context.Response.ContentType = "application/json";
        context.Response.Headers["Cache-Control"] = "no-store";
        context.Response.ContentLength64 = bytes.Length;
        await context.Response.OutputStream.WriteAsync(bytes, ct);
    }

    public static async Task<ApprovedProfileReceipt> FetchApprovedAsync(Uri endpoint, string device, string credential,
        string publicKey, string stagingRoot, CancellationToken ct)
    {
        ValidateEndpoint(endpoint, device, credential);
        using var handler = new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false };
        using var client = new HttpClient(handler)
        {
            BaseAddress = endpoint, Timeout = TimeSpan.FromSeconds(60), MaxResponseContentBufferSize = ApprovedProfiles.MaxPackage
        };
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", credential);
        using var response = await client.GetAsync($"v2/devices/{device}/approved", ct);
        response.EnsureSuccessStatusCode();
        var package = await response.Content.ReadAsByteArrayAsync(ct);
        return await ApprovedProfiles.StageAsync(stagingRoot, device, package, publicKey, ct);
    }

    internal static void ValidateEndpoint(Uri endpoint, string device, string credential)
    {
        if (!FleetStore.ValidDevice(device) || !FleetStore.ValidToken(credential) || !endpoint.IsAbsoluteUri ||
            endpoint.UserInfo.Length != 0 || endpoint.AbsolutePath != "/" || endpoint.Query.Length != 0 || endpoint.Fragment.Length != 0 ||
            !(endpoint.Scheme == "https" || (endpoint.Scheme == "http" && endpoint.Host == "127.0.0.1")))
            throw new ArgumentException("Use an HTTPS origin or explicit local 127.0.0.1 HTTP for testing.");
    }

    internal static HttpClient CreateAgentClient(Uri endpoint, string device, string credential)
    {
        ValidateEndpoint(endpoint, device, credential);
        var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false })
        {
            BaseAddress = endpoint, Timeout = TimeSpan.FromSeconds(30), MaxResponseContentBufferSize = 128 * 1024
        };
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", credential);
        return client;
    }

    internal static async Task<FleetAssignment> ReadAssignmentAsync(HttpClient client, string device, CancellationToken ct)
    {
        using var response = await client.GetAsync($"v2/devices/{device}/policy", ct);
        response.EnsureSuccessStatusCode();
        var assignment = await response.Content.ReadFromJsonAsync<FleetAssignment>(FleetStore.Json, ct)
            ?? throw new InvalidDataException("No policy assignment.");
        FleetStore.ValidateAssignment(assignment, device);
        if (assignment.SchemaVersion != 2) throw new InvalidDataException("Fleet protocol v2 required.");
        return assignment;
    }

    internal static async Task<FleetHeartbeat> SendHeartbeatAsync(HttpClient client, string device, CancellationToken ct)
    {
        using var response = await client.PostAsync($"v2/devices/{device}/heartbeat", null, ct);
        response.EnsureSuccessStatusCode();
        var heartbeat = await response.Content.ReadFromJsonAsync<FleetHeartbeat>(FleetStore.Json, ct)
            ?? throw new InvalidDataException("No heartbeat receipt.");
        if (heartbeat.SchemaVersion != 1 || heartbeat.DeviceId != device || heartbeat.Revision < 1)
            throw new InvalidDataException("Invalid heartbeat receipt.");
        return heartbeat;
    }

    internal static async Task<(FleetSubmission Submission, PolicyAssessment Assessment)> ObserveAsync(
        FleetAssignment assignment, WinStateApplication app, string profile, CancellationToken ct)
    {
        var policy = MonitoringPolicy.Parse(assignment.Policy);
        var assessment = await policy.CheckAsync(app, profile, null, false, ct);
        return (new FleetSubmission(2, Guid.NewGuid().ToString("N"), assignment.PolicySha256,
            assessment.Status, assessment.Matched, assessment.Drift, assessment.Blocked, assessment.Unknown)
        { Revision = assignment.Revision }, assessment);
    }

    internal static async Task<FleetReceipt> SendReportAsync(HttpClient client, string device,
        FleetSubmission submission, CancellationToken ct)
    {
        using var content = new ByteArrayContent(JsonSerializer.SerializeToUtf8Bytes(submission, FleetStore.Json));
        content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        using var sent = await client.PostAsync($"v2/devices/{device}/reports", content, ct);
        sent.EnsureSuccessStatusCode();
        var receipt = await sent.Content.ReadFromJsonAsync<FleetReceipt>(FleetStore.Json, ct)
            ?? throw new InvalidDataException("No receipt.");
        if (receipt.SchemaVersion != 1 || receipt.DeviceId != device || receipt.ReportId != submission.ReportId)
            throw new InvalidDataException("Invalid report receipt.");
        return receipt;
    }

    public static async Task<(FleetReceipt Receipt, PolicyAssessment Assessment)> ReportAsync(
        Uri endpoint, string device, string credential, WinStateApplication app, string profile, CancellationToken ct)
    {
        using var client = CreateAgentClient(endpoint, device, credential);
        var assignment = await ReadAssignmentAsync(client, device, ct);
        var result = await ObserveAsync(assignment, app, profile, ct);
        return (await SendReportAsync(client, device, result.Submission, ct), result.Assessment);
    }
}
