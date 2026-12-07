using System.Security.Cryptography;
using System.Text;
using WinState.Domain.Security;
using YamlDotNet.Core;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace WinState.Core.Profiles;

public sealed record ProfileWorkspace(
    IReadOnlyList<ProfileGitEntry> Git,
    IReadOnlyList<ProfileModuleEntry> PowerShellModules,
    IReadOnlyList<ProfileDirectoryEntry> Directories,
    IReadOnlyList<ProfileFileEntry> Files)
{
    public bool HasResources => Git.Count + PowerShellModules.Count + Directories.Count + Files.Count > 0;
}

public sealed record ProfileGitEntry(string Key, string? Value, string State);
public sealed record ProfileModuleEntry(string Name, string? MinimumVersion, string Repository, string State);
public sealed record ProfileDirectoryEntry(string Path, string State);
public sealed record ProfileFileEntry(string Path, string State, string? Content, string? Source,
    string Encoding, byte[]? SnapshotBytes);

internal static class ProfileWorkspaceLoader
{
    public static async Task<(ProfileWorkspace Workspace, IReadOnlyList<ProfileInput> Assets)> LoadAsync(
        ProfileSourceGraph graph, CancellationToken token)
    {
        var deserializer = new DeserializerBuilder().WithNamingConvention(CamelCaseNamingConvention.Instance)
            .IgnoreUnmatchedProperties().Build();
        var git = new Dictionary<string, ProfileGitEntry>(StringComparer.OrdinalIgnoreCase);
        var modules = new Dictionary<string, ProfileModuleEntry>(StringComparer.OrdinalIgnoreCase);
        var folders = new Dictionary<string, ProfileDirectoryEntry>(StringComparer.OrdinalIgnoreCase);
        var files = new Dictionary<string, FileDocument>(StringComparer.OrdinalIgnoreCase);
        var root = Path.GetDirectoryName(graph.RootPath)!;
        foreach (var layer in graph.Layers)
        {
            WorkspaceDocument? doc;
            try { doc = deserializer.Deserialize<RootDocument>(layer.Yaml)?.Workspace; }
            catch (YamlException exception)
            {
                throw new InvalidDataException($"Некорректная секция workspace в {layer.Origin}.", exception);
            }
            if (doc is null)
                continue;
            foreach (var entry in doc.Git)
            {
                var key = Required(graph, entry.Key, "workspace.git.key");
                var state = State(graph, entry.State);
                if (!GitKeyPattern().IsMatch(key) || (state == "present" && entry.Value is null))
                    throw new InvalidDataException("Некорректная Git запись Workspace.");
                git[key] = new(key, entry.Value is null ? null : graph.Expand(entry.Value), state);
            }
            foreach (var entry in doc.PowerShellModules)
            {
                var name = Required(graph, entry.Name, "workspace.powerShellModules.name");
                var version = entry.MinimumVersion is null ? null : graph.Expand(entry.MinimumVersion).Trim();
                if (version is not null && !System.Version.TryParse(version, out _))
                    throw new InvalidDataException("Некорректная minimumVersion модуля PowerShell.");
                modules[name] = new(name, version, Required(graph, entry.Repository, "workspace.powerShellModules.repository"),
                    State(graph, entry.State));
            }
            foreach (var entry in doc.Directories)
            {
                var path = ResolvePath(Required(graph, entry.Path, "workspace.directories.path"), root, graph);
                folders[path] = new(path, State(graph, entry.State));
            }
            foreach (var entry in doc.Files)
            {
                var path = ResolvePath(Required(graph, entry.Path, "workspace.files.path"), root, graph);
                var state = State(graph, entry.State);
                if (state == "present" && ((entry.Content is not null) == !string.IsNullOrWhiteSpace(entry.Source)))
                    throw new InvalidDataException("Workspace file: укажите ровно одно из content или source.");
                if (state == "present" && !entry.Encoding.Equals("utf-8", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Workspace file: поддерживается только utf-8.");
                files[path] = entry with { Path = path, State = state };
            }
        }

        if (files.Keys.Any(folders.ContainsKey))
            throw new InvalidDataException("Один путь объявлен одновременно как файл и каталог Workspace.");
        // Снимок source файлов берётся единожды; его байты используются в планах и при apply.
        var assets = new Dictionary<string, ProfileInput>(StringComparer.OrdinalIgnoreCase);
        var rawAssets = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        var normalized = new List<ProfileFileEntry>();
        long sum = 0;
        var utf8 = new UTF8Encoding(false, true);
        foreach (var file in files.Values)
        {
            token.ThrowIfCancellationRequested();
            if (file.State == "absent")
            {
                normalized.Add(new(file.Path, file.State, null, null, file.Encoding, null));
                continue;
            }
            string? source = null;
            string? content = file.Content;
            byte[] bytes;
            if (!string.IsNullOrWhiteSpace(file.Source))
            {
                source = ResolvePath(Required(graph, file.Source, "workspace.files.source"), root, graph);
                var relative = Path.GetRelativePath(root, source);
                if (Path.IsPathRooted(relative) || relative == ".." ||
                    relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                    throw new InvalidDataException("Workspace source схемы 2 должен находиться в каталоге профиля.");
                if (!rawAssets.TryGetValue(source, out var raw))
                {
                    SafePaths.RejectLinks(source);
                    var info = new FileInfo(source);
                    if (!info.Exists || info.Length > 16 * 1024 * 1024)
                        throw new InvalidDataException("Workspace source отсутствует или превышает лимит 16 МиБ.");
                    await using var stream = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read);
                    if (stream.Length > 16 * 1024 * 1024)
                        throw new InvalidDataException("Workspace source превышает лимит 16 МиБ.");
                    raw = new byte[(int)stream.Length];
                    await stream.ReadExactlyAsync(raw, token);
                    if (stream.ReadByte() != -1) throw new IOException("Workspace source изменился при чтении.");
                    if (raw.Length > 16 * 1024 * 1024)
                        throw new InvalidDataException("Workspace source превышает лимит 16 МиБ.");
                    rawAssets[source] = raw;
                    assets[source] = new(relative.Replace('\\', '/'), Convert.ToHexString(SHA256.HashData(raw)), "workspace-source");
                }
                bytes = raw;
                if (file.Template)
                {
                    try { bytes = utf8.GetBytes(graph.Expand(utf8.GetString(raw))); }
                    catch (DecoderFallbackException exception)
                    {
                        throw new InvalidDataException("Шаблон Workspace source должен быть корректным UTF-8.", exception);
                    }
                }
            }
            else
            {
                // Inline content is always a text template; do not trim newline/indentation.
                content = graph.Expand(content ?? string.Empty);
                bytes = utf8.GetBytes(content);
            }
            if (SecretGuard.LooksSensitiveValue(Encoding.UTF8.GetString(bytes)))
                throw new InvalidDataException("Workspace source/content содержит формат потенциального секрета.");
            sum += bytes.Length;
            if (sum > 64 * 1024 * 1024)
                throw new InvalidDataException("Workspace payload превышает суммарный лимит 64 МиБ.");
            normalized.Add(new(file.Path, file.State, content, source, file.Encoding, bytes));
        }

        return (new ProfileWorkspace(git.Values.ToArray(), modules.Values.ToArray(), folders.Values.ToArray(),
            normalized), assets.Values.OrderBy(item => item.Path, StringComparer.Ordinal).ToArray());
    }

    private static System.Text.RegularExpressions.Regex GitKeyPattern() =>
        new(@"^[A-Za-z][A-Za-z0-9.-]*\.[A-Za-z0-9][A-Za-z0-9.-]*$", System.Text.RegularExpressions.RegexOptions.CultureInvariant);
    private static string Required(ProfileSourceGraph graph, string value, string field)
    {
        var result = graph.Expand(value).Trim();
        if (result.Length == 0)
            throw new InvalidDataException($"Обязательное поле {field}.");
        return result;
    }

    private static string State(ProfileSourceGraph graph, string state)
    {
        var value = graph.Expand(state).Trim().ToLowerInvariant();
        if (value is not ("present" or "absent"))
            throw new InvalidDataException("Workspace state: present или absent.");
        return value;
    }

    private static string ResolvePath(string path, string root, ProfileSourceGraph graph)
    {
        var expanded = SecretGuard.ExpandEnvironmentPath(path, graph.Secrets.Select(secret => secret.EnvironmentVariable));
        if (expanded == "~")
            expanded = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        else if (expanded.StartsWith("~/", StringComparison.Ordinal) || expanded.StartsWith("~\\", StringComparison.Ordinal))
            expanded = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), expanded[2..]);
        return Path.GetFullPath(Path.IsPathRooted(expanded) ? expanded : Path.Combine(root, expanded));
    }

    private sealed class RootDocument { public WorkspaceDocument? Workspace { get; set; } }
    private sealed class WorkspaceDocument
    {
        public List<GitDocument> Git { get; set; } = [];
        public List<ModuleDocument> PowerShellModules { get; set; } = [];
        public List<DirectoryDocument> Directories { get; set; } = [];
        public List<FileDocument> Files { get; set; } = [];
    }
    private sealed class GitDocument
    {
        public string Key { get; set; } = string.Empty;
        public string? Value { get; set; }
        public string State { get; set; } = "present";
    }
    private sealed class ModuleDocument
    {
        public string Name { get; set; } = string.Empty;
        public string? MinimumVersion { get; set; }
        public string Repository { get; set; } = "PSGallery";
        public string State { get; set; } = "present";
    }
    private sealed class DirectoryDocument
    {
        public string Path { get; set; } = string.Empty;
        public string State { get; set; } = "present";
    }
    private sealed record FileDocument
    {
        public string Path { get; set; } = string.Empty;
        public string State { get; set; } = "present";
        public string? Content { get; set; }
        public string? Source { get; set; }
        public string Encoding { get; set; } = "utf-8";
        public bool Template { get; set; }
    }
}
