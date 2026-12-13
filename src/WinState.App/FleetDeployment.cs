using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace WinState.App;

public sealed record AgentDeployment(
    [property: JsonRequired] int SchemaVersion,
    [property: JsonRequired] string Origin,
    [property: JsonRequired] string DeviceId,
    [property: JsonRequired] string Profile,
    [property: JsonRequired] int IntervalSeconds,
    [property: JsonRequired] int Runs);

public sealed record DeploymentProbe(string DeviceId, string Status, long? Revision, int ExitCode);
public sealed record DeploymentCheck(string DeviceId, bool ProfileValid, bool CredentialAvailable, int ExitCode);

/// <summary>Strict local configuration. Credentials never belong to deployment files.</summary>
public static class FleetDeployment
{
    public const int MaxConfigBytes = 16384;
    private static readonly string[] Fields = ["schemaVersion", "origin", "deviceId", "profile", "intervalSeconds", "runs"];

    public static Uri Validate(AgentDeployment config)
    {
        if (config.SchemaVersion != 1 || !FleetStore.ValidDevice(config.DeviceId) ||
            config.Origin is not { Length: > 0 and <= 2048 } ||
            config.Profile is not { Length: > 0 and <= 4096 } ||
            config.Profile.Any(char.IsControl) ||
            config.IntervalSeconds is < 10 or > 86400 || config.Runs is < 1 or > 1000)
            throw new InvalidDataException("Invalid deployment configuration.");
        if (!Uri.TryCreate(config.Origin, UriKind.Absolute, out var origin))
            throw new InvalidDataException("Invalid deployment origin.");
        FleetTransport.ValidateEndpoint(origin, config.DeviceId, new string('0', 64));
        if (origin.AbsoluteUri != config.Origin)
            throw new InvalidDataException("Use a canonical origin with trailing slash.");
        if (!Path.IsPathFullyQualified(config.Profile) ||
            !string.Equals(Path.GetExtension(config.Profile), ".yaml", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(Path.GetExtension(config.Profile), ".yml", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Deployment requires an absolute local YAML profile path.");
        if (config.Profile.StartsWith(@"\\", StringComparison.Ordinal) || config.Profile.StartsWith("//", StringComparison.Ordinal))
            throw new InvalidDataException("Network paths are not supported.");
        return origin;
    }

    public static AgentDeployment Parse(byte[] bytes)
    {
        if (bytes.Length is 0 or > MaxConfigBytes) throw new InvalidDataException("Deployment configuration size invalid.");
        using var doc = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 4 });
        var names = new HashSet<string>(Fields, StringComparer.Ordinal);
        if (doc.RootElement.ValueKind != JsonValueKind.Object ||
            doc.RootElement.EnumerateObject().Any(p => !names.Remove(p.Name)) || names.Count != 0)
            throw new InvalidDataException("Deployment configuration fields invalid.");
        var config = doc.RootElement.Deserialize<AgentDeployment>(FleetStore.Json)
            ?? throw new InvalidDataException("Deployment configuration missing.");
        _ = Validate(config);
        return config;
    }

    public static async Task<AgentDeployment> ReadAsync(string path, CancellationToken ct)
    {
        SnapshotFiles.RejectLinks(path);
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length is 0 or > MaxConfigBytes) throw new InvalidDataException("Deployment configuration size invalid.");
        var bytes = new byte[(int)stream.Length];
        await stream.ReadExactlyAsync(bytes, ct);
        if (stream.ReadByte() != -1) throw new IOException("Deployment configuration changed.");
        return Parse(bytes);
    }

    public static async Task CreateAsync(string path, AgentDeployment config, CancellationToken ct)
    {
        _ = Validate(config);
        SnapshotFiles.RejectLinks(config.Profile);
        if (!File.Exists(config.Profile)) throw new FileNotFoundException("Local YAML profile missing.");
        var bytes = JsonSerializer.SerializeToUtf8Bytes(config, FleetStore.Json);
        _ = Parse(bytes);
        await SnapshotFiles.WriteNewAsync(path, bytes, ct);
    }

    public static async Task<DeploymentCheck> CheckAsync(AgentDeployment config, WinStateApplication app,
        string? credential, CancellationToken ct)
    {
        _ = Validate(config);
        SnapshotFiles.RejectLinks(config.Profile);
        var validation = await app.ValidateProfileAsync(config.Profile, new Dictionary<string, string>(), ct);
        var hasCredential = FleetStore.ValidToken(credential);
        return new(config.DeviceId, validation.Validation.IsValid, hasCredential,
            !validation.Validation.IsValid ? 3 : hasCredential ? 0 : 6);
    }

    public static async Task<DeploymentProbe> ProbeAsync(AgentDeployment config, string credential, CancellationToken ct)
    {
        var origin = Validate(config);
        using var client = FleetTransport.CreateAgentClient(origin, config.DeviceId, credential);
        try
        {
            // GET only: no heartbeat, report, profile evaluation or machine mutation.
            var assignment = await FleetTransport.ReadAssignmentAsync(client, config.DeviceId, ct);
            return new(config.DeviceId, "reachable", assignment.Revision, 0);
        }
        catch (HttpRequestException ex)
        {
            var status = ex.StatusCode switch
            {
                HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => "authorization-denied",
                HttpStatusCode.NotFound => "endpoint-not-found",
                null => "transport-failure",
                _ => "server-rejected"
            };
            return new(config.DeviceId, status, null, 4);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        { return new(config.DeviceId, "timeout", null, 4); }
        catch (Exception ex) when (ex is InvalidDataException or JsonException)
        { return new(config.DeviceId, "invalid-assignment", null, 4); }
    }

    public static async Task<int> RunAsync(AgentDeployment config, string credential, WinStateApplication app,
        Action<AgentCycleResult> emit, CancellationToken ct)
    {
        var check = await CheckAsync(config, app, credential, ct);
        if (check.ExitCode != 0) return check.ExitCode;
        return await AgentOperations.WatchAsync(Validate(config), config.DeviceId, credential, app,
            config.Profile, config.IntervalSeconds, config.Runs, emit, ct);
    }
}
