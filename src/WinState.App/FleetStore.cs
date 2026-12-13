using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace WinState.App;

public sealed record FleetAssignment(int SchemaVersion, string DeviceId, string PolicySha256, byte[] Policy);
public sealed record FleetSubmission(int SchemaVersion, string ReportId, string PolicySha256,
    string Status, int Matched, int Drift, int Blocked, int Unknown);
public sealed record FleetReceipt(int SchemaVersion, string DeviceId, string ReportId, DateTimeOffset ReceivedAt);
public sealed record FleetJournalEntry(FleetReceipt Receipt, FleetSubmission Submission);

/// <summary>Локальный реестр центра управления. Каталог должен принадлежать доверенному оператору.</summary>
public sealed class FleetStore(string directory)
{
    private readonly string _root = Path.GetFullPath(directory);
    private sealed record DeviceRegistration(string TokenSha256, FleetAssignment Assignment);
    public const int MaxPolicyBytes = 65536;
    public const int MaxSubmissionBytes = 8192;
    public const int MaxReports = 1000;
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    { UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, PropertyNameCaseInsensitive = false, MaxDepth = 12 };

    public static bool ValidDevice(string id) => id is { Length: > 0 and <= 64 } &&
        char.IsAsciiLetterOrDigit(id[0]) && id.All(c => char.IsAsciiLetterOrDigit(c) || c == '-') &&
        id == id.ToLowerInvariant();

    public static bool ValidToken(string? token) => token is { Length: 64 } && token.All(c => char.IsAsciiHexDigit(c));

    private string DevicePath(string device)
    {
        if (!ValidDevice(device)) throw new ArgumentException("Invalid device ID.");
        // Prefix avoids reserved Windows file names.
        return Path.Combine(_root, "device-" + device);
    }

    private static byte[] TokenDigest(string token)
    {
        if (!ValidToken(token)) throw new UnauthorizedAccessException("Invalid device credential.");
        return SHA256.HashData(Convert.FromHexString(token));
    }

    public async Task RegisterFileAsync(string device, string token, string path, CancellationToken ct)
    {
        SnapshotFiles.RejectLinks(path);
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length > MaxPolicyBytes) throw new InvalidDataException("Policy exceeds 64 KiB.");
        var bytes = new byte[(int)stream.Length];
        await stream.ReadExactlyAsync(bytes, ct);
        if (stream.ReadByte() != -1) throw new IOException("Policy changed during read.");
        await RegisterAsync(device, token, bytes, ct);
    }

    public async Task RegisterAsync(string device, string token, byte[] policy, CancellationToken ct)
    {
        var digest = TokenDigest(token);
        _ = MonitoringPolicy.Parse(policy);
        var path = Path.Combine(DevicePath(device), "registration.json");
        var assignment = new FleetAssignment(1, device, SnapshotFiles.Sha256(policy), policy);
        var registration = new DeviceRegistration(Convert.ToHexString(digest), assignment);
        await SnapshotFiles.WriteNewAsync(path, JsonSerializer.SerializeToUtf8Bytes(registration, Json), ct);
    }

    public static void ValidateAssignment(FleetAssignment assignment, string device)
    {
        if (assignment.SchemaVersion != 1 || assignment.DeviceId != device ||
            assignment.Policy is null || assignment.Policy.Length > MaxPolicyBytes ||
            assignment.PolicySha256 != SnapshotFiles.Sha256(assignment.Policy))
            throw new InvalidDataException("Invalid policy assignment.");
        _ = MonitoringPolicy.Parse(assignment.Policy);
    }

    public async Task<FleetAssignment> GetAssignmentAsync(string device, string token, CancellationToken ct)
    {
        var presented = TokenDigest(token);
        DeviceRegistration registration;
        try
        {
            registration = JsonSerializer.Deserialize<DeviceRegistration>(
                await SnapshotFiles.ReadAsync(Path.Combine(DevicePath(device), "registration.json"), ct), Json)
                ?? throw new InvalidDataException("Invalid registration.");
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        { throw new UnauthorizedAccessException("Invalid device credential."); }
        if (!ValidToken(registration.TokenSha256) ||
            !CryptographicOperations.FixedTimeEquals(presented, Convert.FromHexString(registration.TokenSha256)))
            throw new UnauthorizedAccessException("Invalid device credential.");
        ValidateAssignment(registration.Assignment, device);
        return registration.Assignment;
    }

    public async Task<FleetReceipt> AcceptAsync(string device, string token, FleetSubmission submission, CancellationToken ct)
    {
        var assignment = await GetAssignmentAsync(device, token, ct);
        if (submission.SchemaVersion != 1 || !Guid.TryParseExact(submission.ReportId, "N", out var id) ||
            submission.ReportId != id.ToString("N") || submission.PolicySha256 != assignment.PolicySha256 ||
            submission.Status is not ("compliant" or "violation" or "incomplete" or "invalid") ||
            new[] { submission.Matched, submission.Drift, submission.Blocked, submission.Unknown }.Any(n => n < 0 || n > 1000000))
            throw new InvalidDataException("Invalid fleet report.");
        var policy = MonitoringPolicy.Parse(assignment.Policy);
        var total = (long)submission.Matched + submission.Drift + submission.Blocked + submission.Unknown;
        if (submission.Status is "compliant" or "violation")
        {
            if (submission.Blocked != 0 || submission.Unknown != 0 || total < policy.MinResources ||
                (submission.Status == "compliant") != (submission.Drift <= policy.MaxDrift))
                throw new InvalidDataException("Inconsistent policy result.");
        }
        var reports = Path.Combine(DevicePath(device), "reports");
        SnapshotFiles.RejectLinks(reports);
        if (Directory.Exists(reports) && Directory.EnumerateFiles(reports, "*.json").Take(MaxReports).Count() >= MaxReports)
            throw new InvalidOperationException("Device report quota reached.");
        var receipt = new FleetReceipt(1, device, submission.ReportId, DateTimeOffset.UtcNow);
        await SnapshotFiles.WriteNewAsync(Path.Combine(reports, submission.ReportId + ".json"),
            JsonSerializer.SerializeToUtf8Bytes(new FleetJournalEntry(receipt, submission), Json), ct);
        return receipt;
    }

    public async Task<IReadOnlyList<FleetJournalEntry>> ListAsync(string device, CancellationToken ct)
    {
        var reports = Path.Combine(DevicePath(device), "reports");
        SnapshotFiles.RejectLinks(reports);
        if (!Directory.Exists(reports)) return [];
        var entries = new List<FleetJournalEntry>();
        foreach (var file in Directory.EnumerateFiles(reports, "*.json").Take(MaxReports + 1))
        {
            ct.ThrowIfCancellationRequested();
            if (entries.Count >= MaxReports) throw new InvalidDataException("Device report quota exceeded.");
            var entry = JsonSerializer.Deserialize<FleetJournalEntry>(await SnapshotFiles.ReadAsync(file, ct), Json)
                ?? throw new InvalidDataException("Invalid fleet journal.");
            if (entry.Receipt.DeviceId != device || entry.Receipt.ReportId != entry.Submission.ReportId ||
                Path.GetFileNameWithoutExtension(file) != entry.Receipt.ReportId)
                throw new InvalidDataException("Invalid fleet journal identity.");
            entries.Add(entry);
        }
        return entries.OrderByDescending(e => e.Receipt.ReceivedAt).ToArray();
    }
}
