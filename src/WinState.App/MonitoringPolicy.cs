using System.Text.Json;

namespace WinState.App;

/// <summary>Строгая локальная политика наблюдения. Не предоставляет полномочий на apply.</summary>
public sealed class MonitoringPolicy
{
    private MonitoringPolicy(int maxDrift, int minResources, bool allowSnapshot)
    {
        MaxDrift = maxDrift;
        MinResources = minResources;
        AllowSnapshot = allowSnapshot;
    }

    public int MaxDrift { get; }
    public int MinResources { get; }
    public bool AllowSnapshot { get; }

    public static async Task<MonitoringPolicy> LoadAsync(string path, CancellationToken token)
    {
        var bytes = await SnapshotFiles.ReadAsync(Path.GetFullPath(path), token);
        if (bytes.Length > 65536) throw new InvalidDataException("Политика превышает 64 КиБ.");
        return Parse(bytes);
    }

    public static MonitoringPolicy Parse(ReadOnlyMemory<byte> bytes)
    {
        if (bytes.Length > 65536) throw new InvalidDataException("Политика превышает 64 КиБ.");
        using var doc = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 8 });
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object) throw new InvalidDataException("Ожидается JSON-объект политики.");
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var prop in root.EnumerateObject())
            if (prop.Name is not ("schemaVersion" or "maxDrift" or "minResources" or "allowedActions") || !seen.Add(prop.Name))
                throw new InvalidDataException("Неизвестное или повторное поле политики.");
        if (seen.Count != 4 || ReadInt(root, "schemaVersion", 1, 1) != 1)
            throw new InvalidDataException("Неполная или неподдерживаемая политика.");
        var maxDrift = ReadInt(root, "maxDrift", 0, 1000000);
        var minResources = ReadInt(root, "minResources", 1, 1000000);
        var actions = root.GetProperty("allowedActions");
        if (actions.ValueKind != JsonValueKind.Array) throw new InvalidDataException("Ожидается массив allowedActions.");
        var allowed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in actions.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String || item.GetString() is not ("observe" or "snapshot"))
                throw new InvalidDataException("Разрешены только observe и snapshot.");
            if (!allowed.Add(item.GetString()!)) throw new InvalidDataException("Повторное действие политики.");
        }
        if (!allowed.Contains("observe")) throw new InvalidDataException("Политика должна разрешать observe.");
        return new(maxDrift, minResources, allowed.Contains("snapshot"));
    }

    private static int ReadInt(JsonElement root, string key, int min, int max)
    {
        if (!root.TryGetProperty(key, out var value) || value.ValueKind != JsonValueKind.Number ||
            !value.TryGetInt32(out var number) || number < min || number > max)
            throw new InvalidDataException("Некорректное числовое поле политики: " + key);
        return number;
    }

    public async Task<PolicyAssessment> CheckAsync(WinStateApplication app, string profile,
        IReadOnlyDictionary<string, string>? variables, bool snapshot, CancellationToken token)
    {
        if (snapshot && !AllowSnapshot) throw new InvalidOperationException("Политика не разрешает snapshot.");
        if (snapshot)
        {
            var record = await app.RecordSnapshotAsync(profile, variables, token);
            return Evaluate(true, record.IsComplete, record.Resources, record.CapturedAt, record.Id);
        }
        var drift = await app.CheckDriftAsync(profile, variables, null, token);
        return Evaluate(drift.IsValid, drift.IsSupported, drift.Resources, drift.CheckedAt);
    }

    public PolicyAssessment Evaluate(bool valid, bool complete, IReadOnlyList<ResourceObservation> resources,
        DateTimeOffset checkedAt, string? snapshotId = null)
    {
        var matched = resources.Count(r => r.Status == ResourceObservation.Matched);
        var drift = resources.Count(r => r.Status == ResourceObservation.Drift);
        var blocked = resources.Count(r => r.Status == ResourceObservation.Blocked);
        var unknown = resources.Count - matched - drift - blocked;
        var status = !valid ? "invalid" :
            !complete || blocked > 0 || unknown > 0 || resources.Count < MinResources ? "incomplete" :
            drift > MaxDrift ? "violation" : "compliant";
        return new(1, checkedAt, status, matched, drift, blocked, unknown, MinResources, MaxDrift, snapshotId);
    }
}

public sealed record PolicyAssessment(int SchemaVersion, DateTimeOffset CheckedAt, string Status,
    int Matched, int Drift, int Blocked, int Unknown, int MinResources, int MaxDrift, string? SnapshotId)
{
    public int ExitCode => Status switch { "compliant" => 0, "invalid" => 3, "violation" => 10, _ => 6 };
}
