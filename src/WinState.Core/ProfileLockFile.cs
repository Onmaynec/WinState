using System.Security.Cryptography;
using System.Text.Json;
using WinState.Domain.Security;

namespace WinState.Core.Profiles;

public sealed record ProfileLock(
    int SchemaVersion,
    string Profile,
    int ProfileSchemaVersion,
    ProfileTarget Target,
    IReadOnlyList<ProfileInput> Inputs,
    IReadOnlyList<string> Layers,
    string PublicInputsSha256,
    IReadOnlyList<string> SecretReferences);

/// <summary>Проверяет неизменность входов, а не версий удалённых пакетов latest.</summary>
public static class ProfileLockFile
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public static string GetPath(string profilePath) => Path.GetFullPath(profilePath) + ".lock.json";

    public static ProfileLock Create(LoadedProfile loaded)
    {
        var graph = loaded.SourceGraph ?? throw new InvalidDataException("Отсутствует граф профиля.");
        // Только публичные переменные. Имена secret refs фиксируются, но их значения не читаются для fingerprint.
        var variables = graph.Variables.Where(pair => !pair.Key.Equals("profileFile", StringComparison.OrdinalIgnoreCase)
            && !pair.Key.Equals("profileDirectory", StringComparison.OrdinalIgnoreCase))
            .OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase)
            .Select(pair => new { Name = pair.Key.ToUpperInvariant(), pair.Value }).ToArray();
        var workspace = loaded.Workspace;
        var publicInputs = new
        {
            Variables = variables,
            Profile = loaded.Profile,
            Workspace = workspace is null ? null : new
            {
                workspace.Git, workspace.PowerShellModules, workspace.Directories,
                Files = workspace.Files.Select(file => new { file.Path, file.State, file.Source, file.Encoding,
                    Sha256 = file.SnapshotBytes is null ? null : Convert.ToHexString(SHA256.HashData(file.SnapshotBytes)) })
            }
        };
        var fingerprint = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(publicInputs)));
        return new ProfileLock(1, Path.GetFileName(graph.RootPath), graph.SchemaVersion, graph.Target,
            graph.Inputs.OrderBy(input => input.Path, StringComparer.Ordinal).ThenBy(input => input.Kind, StringComparer.Ordinal).ToArray(),
            graph.Layers.Select(layer => layer.Origin).ToArray(), fingerprint,
            graph.Secrets.Select(secret => secret.Name + "=env:" + secret.EnvironmentVariable).ToArray());
    }

    public static async Task VerifyAsync(LoadedProfile loaded, string path, CancellationToken token)
    {
        SafePaths.RejectLinks(path);
        if (!File.Exists(path))
            throw new FileNotFoundException("Lock-файл не найден. Сначала выполните winstate profile lock.", path);
        if (new FileInfo(path).Length > 1024 * 1024)
            throw new InvalidDataException("Lock-файл превышает допустимый размер.");
        var expected = JsonSerializer.Deserialize<ProfileLock>(await File.ReadAllTextAsync(path, token), JsonOptions)
            ?? throw new InvalidDataException("Lock-файл повреждён.");
        var actual = Create(loaded);
        if (expected.SchemaVersion != actual.SchemaVersion || expected.Profile != actual.Profile ||
            expected.ProfileSchemaVersion != actual.ProfileSchemaVersion || expected.Target != actual.Target ||
            expected.Inputs is null || !expected.Inputs.SequenceEqual(actual.Inputs) ||
            expected.Layers is null || !expected.Layers.SequenceEqual(actual.Layers) ||
            expected.PublicInputsSha256 != actual.PublicInputsSha256 ||
            expected.SecretReferences is null || !expected.SecretReferences.SequenceEqual(actual.SecretReferences))
            throw new InvalidDataException("Lock-файл не соответствует выбранным YAML/source, платформе или публичным переменным. Проверьте изменения и явно обновите lock.");
    }

    public static async Task<string> WriteAsync(LoadedProfile loaded, CancellationToken token)
    {
        var path = GetPath(loaded.SourceGraph!.RootPath);
        SafePaths.RejectLinks(path);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        var ownsTemporary = false;
        try
        {
            var bytes = JsonSerializer.SerializeToUtf8Bytes(Create(loaded), JsonOptions);
            await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                4096, FileOptions.WriteThrough))
            {
                ownsTemporary = true;
                await stream.WriteAsync(bytes, token);
                stream.Flush(flushToDisk: true);
            }
            token.ThrowIfCancellationRequested();
            SafePaths.RejectLinks(path);
            File.Move(temporary, path, overwrite: true);
            ownsTemporary = false;
            return path;
        }
        finally { if (ownsTemporary) File.Delete(temporary); }
    }
}
