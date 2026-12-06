using System.Text;
using System.Text.Json;
using WinState.Core.Profiles;

namespace WinState.App;

public sealed record SnapshotRecord(int SchemaVersion, string Id, DateTimeOffset CapturedAt, string Version,
    string ProfileName, string ProfileKey, string ReferenceSha256, bool UsesRuntimeVariables,
    bool IsComplete, IReadOnlyList<ResourceObservation> Resources)
{
    public IReadOnlyList<string> DiagnosticCodes { get; init; } = [];
    public int Matched => Resources.Count(resource => resource.Status == ResourceObservation.Matched);
    public int Drift => Resources.Count(resource => resource.Status == ResourceObservation.Drift);
    public int Blocked => Resources.Count(resource => resource.Status == ResourceObservation.Blocked);
    public int Unknown => Resources.Count(resource => resource.Status == ResourceObservation.Unknown);
}

public sealed record SnapshotDifference(string Id, string Provider, string ResourceType, string Resource,
    string Change, string? BeforeStatus, string? AfterStatus, string? BeforeOperation, string? AfterOperation);

public sealed record SnapshotComparison(string BeforeId, string AfterId, bool ReferenceChanged,
    bool RuntimeVariablesMayDiffer, bool IsConclusive, int Unchanged, IReadOnlyList<SnapshotDifference> Differences);

/// <summary>Локальная append-only история оценок соответствия, не журнал отката и не резервная копия.</summary>
public sealed class SnapshotHistory(UnifiedApplyWorkflow workflow, string homeDirectory)
{
    private readonly string _directory = Path.GetFullPath(Path.Combine(homeDirectory, "snapshots", "history"));
    private static readonly JsonSerializerOptions PayloadOptions = new(JsonSerializerDefaults.Web);

    public async Task<SnapshotRecord> RecordAsync(string profilePath, IReadOnlyDictionary<string, string>? variables,
        IReadOnlyDictionary<string, string?> environment, CancellationToken token)
    {
        var plan = await workflow.ObserveAsync(profilePath, variables, environment, token);
        if (!plan.Validation.IsValid) throw new InvalidDataException("Профиль снимка не прошёл проверку.");
        var graph = plan.Loaded.SourceGraph ?? throw new InvalidDataException("Нет графа профиля.");
        var path = OperatingSystem.IsWindows() ? graph.RootPath.ToUpperInvariant() : graph.RootPath;
        var profileKey = SnapshotFiles.Sha256(JsonSerializer.SerializeToUtf8Bytes(new[]
        { Environment.MachineName, Environment.UserName, graph.Target.Os, graph.Target.Architecture, path }));
        // В отпечаток входят только хеши входных файлов. Значения переменных и текущих ресурсов не хешируются.
        var reference = SnapshotFiles.Sha256(JsonSerializer.SerializeToUtf8Bytes(graph.Inputs
            .OrderBy(item => item.Path, StringComparer.Ordinal).ThenBy(item => item.Kind, StringComparer.Ordinal).ToArray()));
        var record = new SnapshotRecord(1, Guid.NewGuid().ToString("N"), DateTimeOffset.UtcNow, WinStateApplication.Version,
            plan.Loaded.Profile.Metadata.Name, profileKey, reference,
            (variables?.Count ?? 0) > 0 || environment.Keys.Any(key => key.StartsWith("WINSTATE_VAR_", StringComparison.OrdinalIgnoreCase)),
            plan.IsSupported && !plan.Observations.Any(item => item.Status is ResourceObservation.Unknown or ResourceObservation.Blocked), plan.Observations)
        { DiagnosticCodes = plan.Diagnostics.Select(item => item.Code).Distinct(StringComparer.Ordinal).OrderBy(code => code, StringComparer.Ordinal).ToArray() };
        Validate(record, record.Id);
        var payload = JsonSerializer.SerializeToUtf8Bytes(record, PayloadOptions);
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("sha256", SnapshotFiles.Sha256(payload));
            writer.WritePropertyName("snapshot");
            writer.WriteRawValue(payload);
            writer.WriteEndObject();
        }
        await SnapshotFiles.WriteNewAsync(RecordPath(record.Id), buffer.ToArray(), token);
        return record;
    }

    public async Task<IReadOnlyList<SnapshotRecord>> ListAsync(CancellationToken token)
    {
        SnapshotFiles.RejectLinks(_directory);
        if (!Directory.Exists(_directory)) return [];
        var records = new List<SnapshotRecord>();
        foreach (var file in Directory.EnumerateFiles(_directory, "*.json", SearchOption.TopDirectoryOnly))
        {
            token.ThrowIfCancellationRequested();
            records.Add(await ReadAsync(Path.GetFileNameWithoutExtension(file), token));
        }
        return records.OrderByDescending(item => item.CapturedAt).ThenBy(item => item.Id, StringComparer.Ordinal).ToArray();
    }

    public async Task<SnapshotRecord> ReadAsync(string id, CancellationToken token)
    {
        using var document = JsonDocument.Parse(await SnapshotFiles.ReadAsync(RecordPath(id), token));
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("snapshot", out var payload) ||
            payload.ValueKind != JsonValueKind.Object || !root.TryGetProperty("sha256", out var digest) ||
            digest.ValueKind != JsonValueKind.String || digest.GetString() != SnapshotFiles.Sha256(Encoding.UTF8.GetBytes(payload.GetRawText())))
            throw new InvalidDataException("Контрольная сумма записи истории не совпадает.");
        var record = payload.Deserialize<SnapshotRecord>(PayloadOptions) ?? throw new InvalidDataException("Пустая запись истории.");
        Validate(record, id);
        return record;
    }

    public async Task<SnapshotComparison> CompareAsync(string before, string after, string? reportPath, CancellationToken token)
    {
        var comparison = Compare(await ReadAsync(before, token), await ReadAsync(after, token));
        if (!string.IsNullOrWhiteSpace(reportPath))
            await SnapshotFiles.WriteNewAsync(reportPath, JsonSerializer.SerializeToUtf8Bytes(comparison, SnapshotFiles.JsonOptions), token);
        return comparison;
    }

    public static SnapshotComparison Compare(SnapshotRecord before, SnapshotRecord after)
    {
        Validate(before, before.Id);
        Validate(after, after.Id);
        if (before.ProfileKey != after.ProfileKey)
            throw new InvalidDataException("Снимки относятся к разным профилям, машинам или пользователям.");
        var old = before.Resources.ToDictionary(item => item.Id, StringComparer.Ordinal);
        var current = after.Resources.ToDictionary(item => item.Id, StringComparer.Ordinal);
        var differences = new List<SnapshotDifference>();
        var unchanged = 0;
        foreach (var id in old.Keys.Union(current.Keys, StringComparer.Ordinal).OrderBy(id => id, StringComparer.Ordinal))
        {
            old.TryGetValue(id, out var a);
            current.TryGetValue(id, out var b);
            string change;
            if (a is null) change = "added";
            else if (b is null) change = "removed";
            else if (a.Status == b.Status && a.Operation == b.Operation && a.Risk == b.Risk) { unchanged++; continue; }
            else if (a.Status == ResourceObservation.Unknown || b.Status == ResourceObservation.Unknown) change = "unknown";
            else if (a.Status == ResourceObservation.Matched && b.Status != ResourceObservation.Matched) change = "new-drift";
            else if (a.Status != ResourceObservation.Matched && b.Status == ResourceObservation.Matched) change = "resolved";
            else change = "changed";
            var resource = b ?? a!;
            differences.Add(new(id, resource.Provider, resource.ResourceType, resource.Resource, change,
                a?.Status, b?.Status, a?.Operation, b?.Operation));
        }
        var referenceChanged = before.ReferenceSha256 != after.ReferenceSha256;
        var runtimeVariables = before.UsesRuntimeVariables || after.UsesRuntimeVariables;
        return new(before.Id, after.Id, referenceChanged, runtimeVariables,
            before.IsComplete && after.IsComplete && !referenceChanged && !runtimeVariables, unchanged, differences);
    }

    private string RecordPath(string id)
    {
        if (!Guid.TryParseExact(id, "N", out var parsed) || parsed.ToString("N") != id)
            throw new ArgumentException("ID снимка должен быть 32-символьным GUID в нижнем регистре.");
        return Path.Combine(_directory, id + ".json");
    }

    private static void Validate(SnapshotRecord record, string id)
    {
        if (record.SchemaVersion != 1 || record.Id != id || !Guid.TryParseExact(record.Id, "N", out var guid) || guid.ToString("N") != record.Id ||
            string.IsNullOrWhiteSpace(record.ProfileName) || string.IsNullOrWhiteSpace(record.Version) ||
            record.CapturedAt == default || !IsHash(record.ProfileKey) || !IsHash(record.ReferenceSha256) || record.Resources is null ||
            record.Resources.Any(item => item is null || !IsHash(item.Id) || string.IsNullOrWhiteSpace(item.Provider) ||
                string.IsNullOrWhiteSpace(item.ResourceType) || string.IsNullOrWhiteSpace(item.Resource) ||
                item.Status is not (ResourceObservation.Matched or ResourceObservation.Drift or ResourceObservation.Blocked or ResourceObservation.Unknown) ||
                (item.Status is ResourceObservation.Matched or ResourceObservation.Unknown ? item.Operation is not null || item.Risk is not null :
                    string.IsNullOrWhiteSpace(item.Operation) || string.IsNullOrWhiteSpace(item.Risk))) ||
            record.Resources.Select(item => item.Id).Distinct(StringComparer.Ordinal).Count() != record.Resources.Count ||
            record.IsComplete && record.Resources.Any(item => item.Status is ResourceObservation.Unknown or ResourceObservation.Blocked))
            throw new InvalidDataException("Некорректная запись истории снимков.");
    }

    private static bool IsHash(string? value) => value is { Length: 64 } && value.All(Uri.IsHexDigit);
}
