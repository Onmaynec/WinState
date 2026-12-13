using System.Net;
using System.Text;
using System.Text.Json;

namespace WinState.App;

public sealed record AgentQueueStatus(string DeviceId, bool Pending, int Retired);
public sealed record AgentCycleResult(string Status, int ExitCode, string? ReportId, bool Retried, bool Retired);

/// <summary>One durable outstanding observation per origin and device. Exclusive local lease.</summary>
public sealed class AgentOutbox : IDisposable
{
    private readonly string _root;
    private readonly string _device;
    private readonly FileStream _gate;
    private string PendingPath => Path.Combine(_root, "pending.json");
    private string RetiredPath => Path.Combine(_root, "retired");
    private const int MaxRetired = 1000;

    public AgentOutbox(string home, Uri endpoint, string device)
    {
        FleetTransport.ValidateEndpoint(endpoint, device, new string('0', 64));
        _device = device;
        var identity = SnapshotFiles.Sha256(Encoding.UTF8.GetBytes(endpoint.AbsoluteUri + "\n" + device));
        _root = Path.Combine(Path.GetFullPath(home), "agent-outbox", identity);
        SnapshotFiles.RejectLinks(_root);
        Directory.CreateDirectory(_root);
        var lockPath = Path.Combine(_root, ".agent.lock");
        SnapshotFiles.RejectLinks(lockPath);
        _gate = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
    }

    private static void Validate(FleetSubmission submission)
    {
        if (submission.SchemaVersion != 2 || submission.Revision < 1 ||
            !Guid.TryParseExact(submission.ReportId, "N", out var id) || submission.ReportId != id.ToString("N") ||
            submission.PolicySha256 is not { Length: 64 } || !submission.PolicySha256.All(char.IsAsciiHexDigit) ||
            submission.Status is not ("compliant" or "violation" or "incomplete" or "invalid") ||
            new[] { submission.Matched, submission.Drift, submission.Blocked, submission.Unknown }.Any(n => n is < 0 or > 1000000))
            throw new InvalidDataException("Invalid pending report.");
    }

    public async Task<FleetSubmission?> ReadAsync(CancellationToken ct)
    {
        SnapshotFiles.RejectLinks(PendingPath);
        if (!File.Exists(PendingPath)) return null;
        if (new FileInfo(PendingPath).Length > FleetStore.MaxSubmissionBytes)
            throw new InvalidDataException("Pending report too large.");
        var submission = JsonSerializer.Deserialize<FleetSubmission>(await SnapshotFiles.ReadAsync(PendingPath, ct), FleetStore.Json)
            ?? throw new InvalidDataException("Invalid pending report.");
        Validate(submission);
        return submission;
    }

    public async Task EnqueueAsync(FleetSubmission submission, CancellationToken ct)
    {
        Validate(submission);
        await SnapshotFiles.WriteNewAsync(PendingPath, JsonSerializer.SerializeToUtf8Bytes(submission, FleetStore.Json), ct);
    }

    public async Task AcknowledgeAsync(FleetReceipt receipt, CancellationToken ct)
    {
        var pending = await ReadAsync(ct) ?? throw new InvalidOperationException("No pending report.");
        if (receipt.SchemaVersion != 1 || receipt.DeviceId != _device || receipt.ReportId != pending.ReportId)
            throw new InvalidDataException("Receipt does not match pending report.");
        ct.ThrowIfCancellationRequested();
        SnapshotFiles.RejectLinks(PendingPath);
        File.Delete(PendingPath);
    }

    public async Task<bool> RetireStaleAsync(FleetAssignment assignment, CancellationToken ct)
    {
        FleetStore.ValidateAssignment(assignment, _device);
        var pending = await ReadAsync(ct);
        if (pending is null || (pending.Revision == assignment.Revision && pending.PolicySha256 == assignment.PolicySha256))
            return false;
        // Never discard a pending observation: preserve it for operator inspection.
        if (assignment.Revision <= pending.Revision) throw new InvalidDataException("Server revision regressed or policy changed without revision.");
        SnapshotFiles.RejectLinks(RetiredPath);
        if (Directory.Exists(RetiredPath) && Directory.EnumerateFiles(RetiredPath, "*.json").Take(MaxRetired).Count() >= MaxRetired)
            throw new InvalidOperationException("Retired report quota reached; archive protected outbox manually.");
        Directory.CreateDirectory(RetiredPath);
        var target = Path.Combine(RetiredPath, pending.ReportId + ".json");
        SnapshotFiles.RequireNew(target);
        ct.ThrowIfCancellationRequested();
        File.Move(PendingPath, target, overwrite: false);
        return true;
    }

    public AgentQueueStatus Status()
    {
        SnapshotFiles.RejectLinks(PendingPath);
        SnapshotFiles.RejectLinks(RetiredPath);
        return new(_device, File.Exists(PendingPath), Directory.Exists(RetiredPath)
            ? Directory.EnumerateFiles(RetiredPath, "*.json").Take(MaxRetired + 1).Count() : 0);
    }

    public void Dispose() => _gate.Dispose();
}

/// <summary>Foreground observation only; no cached-policy execution, remote commands, or apply.</summary>
public static class AgentOperations
{
    public static async Task<AgentCycleResult> RunCycleAsync(HttpClient client, string device, AgentOutbox queue,
        WinStateApplication app, string profile, CancellationToken ct)
    {
        _ = await FleetTransport.SendHeartbeatAsync(client, device, ct);
        var assignment = await FleetTransport.ReadAssignmentAsync(client, device, ct);
        var retired = await queue.RetireStaleAsync(assignment, ct);
        var pending = await queue.ReadAsync(ct);
        if (pending is not null)
        {
            var receipt = await FleetTransport.SendReportAsync(client, device, pending, ct);
            await queue.AcknowledgeAsync(receipt, ct);
            return new(pending.Status, ExitCode(pending.Status), pending.ReportId, true, retired);
        }
        var result = await FleetTransport.ObserveAsync(assignment, app, profile, ct);
        await queue.EnqueueAsync(result.Submission, ct);
        var accepted = await FleetTransport.SendReportAsync(client, device, result.Submission, ct);
        await queue.AcknowledgeAsync(accepted, ct);
        return new(result.Assessment.Status, result.Assessment.ExitCode, accepted.ReportId, false, retired);
    }

    private static int ExitCode(string status) => status switch
    { "compliant" => 0, "invalid" => 3, "violation" => 10, _ => 6 };

    public static async Task<int> WatchAsync(Uri endpoint, string device, string credential,
        WinStateApplication app, string profile, int intervalSeconds, int runs,
        Action<AgentCycleResult> emit, CancellationToken ct)
    {
        if (intervalSeconds is < 10 or > 86400 || runs is < 1 or > 1000)
            throw new ArgumentException("Expected 10..86400 seconds and 1..1000 cycles.");
        using var client = FleetTransport.CreateAgentClient(endpoint, device, credential);
        using var queue = new AgentOutbox(app.Options.HomeDirectory, endpoint, device);
        var last = 0;
        for (var i = 0; i < runs; i++)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var result = await RunCycleAsync(client, device, queue, app, profile, ct);
                emit(result);
                last = result.ExitCode;
            }
            catch (HttpRequestException ex) when (ex.StatusCode is null or HttpStatusCode.RequestTimeout or
                HttpStatusCode.TooManyRequests or HttpStatusCode.Conflict || (int?)ex.StatusCode >= 500)
            {
                emit(new("delivery-unavailable", 4, null, false, false));
                last = 4;
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                emit(new("delivery-timeout", 4, null, false, false));
                last = 4;
            }
            if (i + 1 < runs) await Task.Delay(TimeSpan.FromSeconds(intervalSeconds), ct);
        }
        return last;
    }
}
