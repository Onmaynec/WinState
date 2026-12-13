using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace WinState.App;

public sealed record FleetAssignment(int SchemaVersion, string DeviceId, string PolicySha256, byte[] Policy)
{
    public long Revision { get; init; } = 1;
}
public sealed record FleetSubmission(int SchemaVersion, string ReportId, string PolicySha256,
    string Status, int Matched, int Drift, int Blocked, int Unknown)
{
    public long Revision { get; init; } = 1;
}
public sealed record FleetReceipt(int SchemaVersion, string DeviceId, string ReportId, DateTimeOffset ReceivedAt);
public sealed record FleetJournalEntry(FleetReceipt Receipt, FleetSubmission Submission);
public sealed record FleetDeviceStatus(string DeviceId, long Revision, bool Revoked, string PolicySha256,
    int ActiveReports, int ArchivedReports)
{
    public DateTimeOffset? LastHeartbeatAt { get; init; }
}
public sealed record FleetHeartbeat(int SchemaVersion, string DeviceId, long Revision, DateTimeOffset ReceivedAt);

/// <summary>Локальный реестр. Один сервер и доверенные операторы; операции устройства сериализуются файловой блокировкой.</summary>
public sealed class FleetStore(string directory)
{
    private readonly string _root = Path.GetFullPath(directory);
    private sealed record DeviceRegistration(string TokenSha256, FleetAssignment Assignment)
    {
        public bool Revoked { get; init; }
    }
    public string ApprovalRoot => Path.Combine(_root, "approved-profiles");
    public const int MaxPolicyBytes = 65536;
    public const int MaxSubmissionBytes = 8192;
    public const int MaxReports = 1000;
    public const int MaxArchivedReports = 100000;
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    { UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, PropertyNameCaseInsensitive = false, MaxDepth = 12 };

    public static bool ValidDevice(string id) => id is { Length: > 0 and <= 64 } &&
        char.IsAsciiLetterOrDigit(id[0]) && id.All(c => char.IsAsciiLetterOrDigit(c) || c == '-') &&
        id == id.ToLowerInvariant();

    public static bool ValidToken(string? token) => token is { Length: 64 } && token.All(c => char.IsAsciiHexDigit(c));

    private string DevicePath(string device)
    {
        if (!ValidDevice(device)) throw new ArgumentException("Invalid device ID.");
        return Path.Combine(_root, "device-" + device);
    }

    private static byte[] TokenDigest(string token)
    {
        if (!ValidToken(token)) throw new UnauthorizedAccessException("Invalid device credential.");
        return SHA256.HashData(Convert.FromHexString(token));
    }

    private FileStream Lock(string device, bool create = false)
    {
        var path = DevicePath(device);
        SnapshotFiles.RejectLinks(path);
        if (create) Directory.CreateDirectory(path);
        else if (!Directory.Exists(path)) throw new UnauthorizedAccessException("Unknown device.");
        var lockPath = Path.Combine(path, ".lifecycle.lock");
        SnapshotFiles.RejectLinks(lockPath);
        // Never remove this lock file; a different process must open the same inode.
        return new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
    }

    private static async Task<byte[]> ReadPolicyAsync(string path, CancellationToken ct)
    {
        SnapshotFiles.RejectLinks(path);
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length > MaxPolicyBytes) throw new InvalidDataException("Policy exceeds 64 KiB.");
        var bytes = new byte[(int)stream.Length];
        await stream.ReadExactlyAsync(bytes, ct);
        if (stream.ReadByte() != -1) throw new IOException("Policy changed during read.");
        _ = MonitoringPolicy.Parse(bytes);
        return bytes;
    }

    public async Task RegisterFileAsync(string device, string token, string path, CancellationToken ct)
        => await RegisterAsync(device, token, await ReadPolicyAsync(path, ct), ct);

    public async Task RegisterAsync(string device, string token, byte[] policy, CancellationToken ct)
    {
        var digest = TokenDigest(token);
        _ = MonitoringPolicy.Parse(policy);
        using var gate = Lock(device, create: true);
        var path = Path.Combine(DevicePath(device), "registration.json");
        var assignment = new FleetAssignment(2, device, SnapshotFiles.Sha256(policy), policy);
        var registration = new DeviceRegistration(Convert.ToHexString(digest), assignment);
        await SnapshotFiles.WriteNewAsync(path, JsonSerializer.SerializeToUtf8Bytes(registration, Json), ct);
    }

    public static void ValidateAssignment(FleetAssignment assignment, string device)
    {
        if (assignment.SchemaVersion is not (1 or 2) || assignment.Revision < 1 ||
            (assignment.SchemaVersion == 1 && assignment.Revision != 1) || assignment.DeviceId != device ||
            assignment.Policy is null || assignment.Policy.Length > MaxPolicyBytes ||
            assignment.PolicySha256 != SnapshotFiles.Sha256(assignment.Policy))
            throw new InvalidDataException("Invalid policy assignment.");
        _ = MonitoringPolicy.Parse(assignment.Policy);
    }

    private async Task<DeviceRegistration> ReadRegistrationAsync(string device, CancellationToken ct)
    {
        var path = Path.Combine(DevicePath(device), "registration.json");
        DeviceRegistration registration;
        try
        {
            registration = JsonSerializer.Deserialize<DeviceRegistration>(await SnapshotFiles.ReadAsync(path, ct), Json)
                ?? throw new InvalidDataException("Invalid registration.");
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        { throw new UnauthorizedAccessException("Invalid device credential."); }
        if (!ValidToken(registration.TokenSha256) || registration.Assignment is null)
            throw new InvalidDataException("Invalid registration.");
        ValidateAssignment(registration.Assignment, device);
        return registration;
    }

    private async Task<FleetAssignment> AuthenticateAsync(string device, string token, CancellationToken ct)
    {
        var presented = TokenDigest(token);
        var registration = await ReadRegistrationAsync(device, ct);
        if (registration.Revoked ||
            !CryptographicOperations.FixedTimeEquals(presented, Convert.FromHexString(registration.TokenSha256)))
            throw new UnauthorizedAccessException("Invalid device credential.");
        // Schema-1 registrations from 2.0.0 become revision 1 on the v2 wire.
        return registration.Assignment with { SchemaVersion = 2 };
    }

    public async Task<FleetAssignment> GetAssignmentAsync(string device, string token, CancellationToken ct)
    {
        using var gate = Lock(device);
        return await AuthenticateAsync(device, token, ct);
    }

    private static long NextRevision(FleetAssignment assignment)
    {
        if (assignment.Revision == long.MaxValue) throw new InvalidOperationException("Revision exhausted.");
        return assignment.Revision + 1;
    }

    private async Task SaveRegistrationAsync(string device, DeviceRegistration registration, CancellationToken ct)
    {
        var path = Path.Combine(DevicePath(device), "registration.json");
        SnapshotFiles.RejectLinks(path);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".pending";
        try
        {
            await SnapshotFiles.WriteNewAsync(temporary, JsonSerializer.SerializeToUtf8Bytes(registration, Json), ct);
            ct.ThrowIfCancellationRequested();
            SnapshotFiles.RejectLinks(path);
            // Same-directory rename; previous registration remains valid if interrupted before replacement.
            File.Move(temporary, path, overwrite: true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    public async Task RevokeAsync(string device, CancellationToken ct)
    {
        using var gate = Lock(device);
        var current = await ReadRegistrationAsync(device, ct);
        if (current.Revoked) return;
        await SaveRegistrationAsync(device, current with { Revoked = true, Assignment = current.Assignment with
        { SchemaVersion = 2, Revision = NextRevision(current.Assignment) } }, ct);
    }

    public async Task RotateAsync(string device, string newToken, CancellationToken ct)
    {
        var digest = TokenDigest(newToken);
        using var gate = Lock(device);
        var current = await ReadRegistrationAsync(device, ct);
        if (CryptographicOperations.FixedTimeEquals(digest, Convert.FromHexString(current.TokenSha256)))
            throw new InvalidOperationException("Use a new device credential.");
        // Revocation is reversed only by explicit rotation with a different credential.
        await SaveRegistrationAsync(device, current with { Revoked = false, TokenSha256 = Convert.ToHexString(digest),
            Assignment = current.Assignment with { SchemaVersion = 2, Revision = NextRevision(current.Assignment) } }, ct);
    }

    public async Task AssignFileAsync(string device, string path, CancellationToken ct)
        => await AssignAsync(device, await ReadPolicyAsync(path, ct), ct);

    public async Task AssignAsync(string device, byte[] policy, CancellationToken ct)
    {
        _ = MonitoringPolicy.Parse(policy);
        using var gate = Lock(device);
        var current = await ReadRegistrationAsync(device, ct);
        var assignment = new FleetAssignment(2, device, SnapshotFiles.Sha256(policy), policy)
        { Revision = NextRevision(current.Assignment) };
        await SaveRegistrationAsync(device, current with { Assignment = assignment }, ct);
    }

    private string ReportDirectory(string device, bool archived) =>
        Path.Combine(DevicePath(device), archived ? "archive" : "reports");

    private static IEnumerable<string> ReportFiles(string directory)
    {
        SnapshotFiles.RejectLinks(directory);
        return Directory.Exists(directory) ? Directory.EnumerateFiles(directory, "*.json") : [];
    }

    public async Task<FleetHeartbeat> HeartbeatAsync(string device, string token, CancellationToken ct)
    {
        using var gate = Lock(device);
        var assignment = await AuthenticateAsync(device, token, ct);
        var heartbeat = new FleetHeartbeat(1, device, assignment.Revision, DateTimeOffset.UtcNow);
        var path = Path.Combine(DevicePath(device), "heartbeat.json");
        SnapshotFiles.RejectLinks(path);
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".pending";
        try
        {
            await SnapshotFiles.WriteNewAsync(temp, JsonSerializer.SerializeToUtf8Bytes(heartbeat, Json), ct);
            ct.ThrowIfCancellationRequested();
            SnapshotFiles.RejectLinks(path);
            File.Move(temp, path, overwrite: true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
        return heartbeat;
    }

    private async Task<DateTimeOffset?> LastHeartbeatAsync(string device, long revision, CancellationToken ct)
    {
        var path = Path.Combine(DevicePath(device), "heartbeat.json");
        SnapshotFiles.RejectLinks(path);
        if (!File.Exists(path)) return null;
        var heartbeat = JsonSerializer.Deserialize<FleetHeartbeat>(await SnapshotFiles.ReadAsync(path, ct), Json)
            ?? throw new InvalidDataException("Invalid heartbeat.");
        if (heartbeat.SchemaVersion != 1 || heartbeat.DeviceId != device || heartbeat.Revision < 1 ||
            heartbeat.Revision > revision) throw new InvalidDataException("Invalid heartbeat identity.");
        return heartbeat.Revision == revision ? heartbeat.ReceivedAt : null;
    }

    public async Task<FleetDeviceStatus> StatusAsync(string device, CancellationToken ct)
    {
        using var gate = Lock(device);
        return await StatusUnlockedAsync(device, ct);
    }

    private async Task<FleetDeviceStatus> StatusUnlockedAsync(string device, CancellationToken ct)
    {
        var registration = await ReadRegistrationAsync(device, ct);
        return new(device, registration.Assignment.Revision, registration.Revoked, registration.Assignment.PolicySha256,
            ReportFiles(ReportDirectory(device, false)).Take(MaxReports + 1).Count(),
            ReportFiles(ReportDirectory(device, true)).Take(MaxArchivedReports + 1).Count())
        { LastHeartbeatAt = await LastHeartbeatAsync(device, registration.Assignment.Revision, ct) };
    }

    private IEnumerable<string> DeviceIds()
    {
        SnapshotFiles.RejectLinks(_root);
        if (!Directory.Exists(_root)) yield break;
        foreach (var path in Directory.EnumerateDirectories(_root, "device-*").OrderBy(p => p, StringComparer.Ordinal))
        {
            var name = Path.GetFileName(path);
            if (!name.StartsWith("device-", StringComparison.Ordinal) || !ValidDevice(name[7..]))
                throw new InvalidDataException("Invalid device directory.");
            yield return name[7..];
        }
    }

    public async Task<IReadOnlyList<FleetDeviceStatus>> DevicesAsync(CancellationToken ct)
    {
        var statuses = new List<FleetDeviceStatus>();
        foreach (var device in DeviceIds())
        {
            ct.ThrowIfCancellationRequested();
            statuses.Add(await StatusAsync(device, ct));
        }
        return statuses;
    }

    public async Task<FleetOverview> OverviewAsync(int freshnessSeconds, CancellationToken ct)
    {
        FleetObservability.ValidateFreshness(freshnessSeconds);
        var rows = new List<FleetObservation>();
        var now = DateTimeOffset.UtcNow;
        foreach (var device in DeviceIds())
        {
            ct.ThrowIfCancellationRequested();
            if (rows.Count >= FleetObservability.MaxDevices)
                throw new InvalidOperationException("Fleet overview device limit exceeded.");
            using var gate = Lock(device);
            var status = await StatusUnlockedAsync(device, ct);
            if (status.ActiveReports > MaxReports || status.ArchivedReports > MaxArchivedReports)
                throw new InvalidDataException("Device report quota exceeded.");
            // Overview intentionally scans the active journal only. Archived observations
            // are historical and cannot silently turn an empty active journal into current evidence.
            FleetJournalEntry? latest = null;
            foreach (var file in ReportFiles(ReportDirectory(device, false)).Take(MaxReports + 1))
            {
                ct.ThrowIfCancellationRequested();
                var entry = await ReadEntryAsync(file, device, ct);
                FleetObservability.ValidateEntry(entry);
                if (entry.Submission.Revision != status.Revision || entry.Submission.PolicySha256 != status.PolicySha256)
                    continue;
                if (latest is null || FleetObservability.NewestFirst.Compare(entry, latest) < 0) latest = entry;
            }
            rows.Add(FleetObservability.Classify(status, latest, now, freshnessSeconds));
        }
        return FleetObservability.Summarize(rows, now, freshnessSeconds);
    }

    public async Task<IReadOnlyList<FleetJournalEntry>> QueryAsync(string device, bool archived, string status,
        DateTimeOffset? since, int limit, CancellationToken ct)
    {
        FleetObservability.ValidateQuery(status, limit);
        using var gate = Lock(device);
        _ = await ReadRegistrationAsync(device, ct);
        var max = archived ? MaxArchivedReports : MaxReports;
        var selected = new SortedSet<FleetJournalEntry>(FleetObservability.NewestFirst);
        var scanned = 0;
        foreach (var file in ReportFiles(ReportDirectory(device, archived)).Take(max + 1))
        {
            ct.ThrowIfCancellationRequested();
            if (++scanned > max) throw new InvalidDataException("Device report quota exceeded.");
            var entry = await ReadEntryAsync(file, device, ct);
            FleetObservability.ValidateEntry(entry);
            if ((status != "all" && entry.Submission.Status != status) ||
                (since.HasValue && entry.Receipt.ReceivedAt < since.Value)) continue;
            selected.Add(entry);
            if (selected.Count > limit) selected.Remove(selected.Max!);
        }
        return selected.ToArray();
    }

    public async Task<FleetReceipt> AcceptAsync(string device, string token, FleetSubmission submission, CancellationToken ct)
    {
        using var gate = Lock(device);
        var assignment = await AuthenticateAsync(device, token, ct);
        if (submission.SchemaVersion != 2 || !Guid.TryParseExact(submission.ReportId, "N", out var id) ||
            submission.ReportId != id.ToString("N"))
            throw new InvalidDataException("Invalid report identity.");
        var reports = ReportDirectory(device, false);
        var archive = ReportDirectory(device, true);
        var activePath = Path.Combine(reports, submission.ReportId + ".json");
        var archivedPath = Path.Combine(archive, submission.ReportId + ".json");
        // An identical retry is a receipt lookup, never a new write. Auth is still mandatory.
        foreach (var existing in new[] { activePath, archivedPath })
        {
            SnapshotFiles.RejectLinks(existing);
            if (!File.Exists(existing)) continue;
            var prior = await ReadEntryAsync(existing, device, ct);
            if (prior.Submission != submission) throw new IOException("Report ID already used by different content.");
            return prior.Receipt;
        }
        if (submission.Revision != assignment.Revision || submission.PolicySha256 != assignment.PolicySha256 ||
            submission.Status is not ("compliant" or "violation" or "incomplete" or "invalid") ||
            new[] { submission.Matched, submission.Drift, submission.Blocked, submission.Unknown }.Any(n => n < 0 || n > 1000000))
            throw new InvalidDataException("Invalid or stale fleet report.");
        var policy = MonitoringPolicy.Parse(assignment.Policy);
        var total = (long)submission.Matched + submission.Drift + submission.Blocked + submission.Unknown;
        if (submission.Status is "compliant" or "violation")
        {
            if (submission.Blocked != 0 || submission.Unknown != 0 || total < policy.MinResources ||
                (submission.Status == "compliant") != (submission.Drift <= policy.MaxDrift))
                throw new InvalidDataException("Inconsistent policy result.");
        }
        SnapshotFiles.RequireNew(archivedPath);
        if (ReportFiles(reports).Take(MaxReports).Count() >= MaxReports)
            throw new InvalidOperationException("Device report quota reached.");
        var receipt = new FleetReceipt(1, device, submission.ReportId, DateTimeOffset.UtcNow);
        await SnapshotFiles.WriteNewAsync(activePath,
            JsonSerializer.SerializeToUtf8Bytes(new FleetJournalEntry(receipt, submission), Json), ct);
        return receipt;
    }

    private static async Task<FleetJournalEntry> ReadEntryAsync(string file, string device, CancellationToken ct)
    {
        var entry = JsonSerializer.Deserialize<FleetJournalEntry>(await SnapshotFiles.ReadAsync(file, ct), Json)
            ?? throw new InvalidDataException("Invalid fleet journal.");
        if (entry.Receipt is null || entry.Submission is null || entry.Receipt.SchemaVersion != 1 ||
            entry.Submission.SchemaVersion is not (1 or 2) || entry.Submission.Revision < 1 ||
            entry.Receipt.DeviceId != device || entry.Receipt.ReportId != entry.Submission.ReportId ||
            !Guid.TryParseExact(entry.Receipt.ReportId, "N", out var id) || entry.Receipt.ReportId != id.ToString("N") ||
            Path.GetFileNameWithoutExtension(file) != entry.Receipt.ReportId)
            throw new InvalidDataException("Invalid fleet journal identity.");
        return entry;
    }

    public async Task<IReadOnlyList<FleetJournalEntry>> ListAsync(string device, CancellationToken ct, bool archived = false)
    {
        using var gate = Lock(device);
        _ = await ReadRegistrationAsync(device, ct);
        var max = archived ? MaxArchivedReports : MaxReports;
        var entries = new List<FleetJournalEntry>();
        foreach (var file in ReportFiles(ReportDirectory(device, archived)).Take(max + 1))
        {
            ct.ThrowIfCancellationRequested();
            if (entries.Count >= max) throw new InvalidDataException("Device report quota exceeded.");
            entries.Add(await ReadEntryAsync(file, device, ct));
        }
        return entries.OrderByDescending(e => e.Receipt.ReceivedAt).ThenBy(e => e.Receipt.ReportId, StringComparer.Ordinal).ToArray();
    }

    public async Task<int> ArchiveAsync(string device, DateTimeOffset before, CancellationToken ct)
    {
        using var gate = Lock(device);
        _ = await ReadRegistrationAsync(device, ct);
        var archive = ReportDirectory(device, true);
        var count = ReportFiles(archive).Take(MaxArchivedReports + 1).Count();
        var selected = new List<string>();
        foreach (var file in ReportFiles(ReportDirectory(device, false)).Take(MaxReports + 1))
        {
            ct.ThrowIfCancellationRequested();
            var entry = await ReadEntryAsync(file, device, ct);
            if (entry.Receipt.ReceivedAt < before) selected.Add(file);
        }
        if (selected.Count > MaxReports || count + selected.Count > MaxArchivedReports)
            throw new InvalidOperationException("Archive quota exceeded.");
        foreach (var file in selected)
            SnapshotFiles.RequireNew(Path.Combine(archive, Path.GetFileName(file)));
        if (selected.Count == 0) return 0;
        Directory.CreateDirectory(archive);
        foreach (var file in selected)
        {
            ct.ThrowIfCancellationRequested();
            var destination = Path.Combine(archive, Path.GetFileName(file));
            SnapshotFiles.RejectLinks(file);
            SnapshotFiles.RequireNew(destination);
            File.Move(file, destination, overwrite: false);
        }
        return selected.Count;
    }
}
