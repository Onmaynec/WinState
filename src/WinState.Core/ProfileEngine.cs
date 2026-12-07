using System.Text.RegularExpressions;
using WinState.Domain.Profiles;
using WinState.Domain.Security;
using YamlDotNet.Core;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace WinState.Core.Profiles;

public sealed record ProfileLoadOptions(
    IReadOnlyDictionary<string, string>? Variables = null,
    IReadOnlyDictionary<string, string?>? Environment = null,
    bool IgnoreLock = false,
    bool RequireLock = false,
    bool AllowMissingSecrets = false);

public sealed record PortableYamlReferences(int SchemaVersion, IReadOnlyList<string> Modules,
    IReadOnlyList<string> WorkspaceSources);

public sealed record LoadedProfile(
    WinStateProfile Profile,
    IReadOnlyList<string> SourceFiles,
    IReadOnlyDictionary<string, string> Variables)
{
    public ProfileSourceGraph? SourceGraph { get; init; }
    public ProfileWorkspace? Workspace { get; init; }
}

/// <summary>Загружает, объединяет и нормализует декларативные YAML-профили WinState.</summary>
public sealed class ProfileEngine
{
    public static PortableYamlReferences InspectPortableYaml(byte[] bytes, int fallbackVersion = 1)
        => ProfileGraphLoader.InspectPortableYaml(bytes, fallbackVersion);

    private static readonly Regex WindowsRootedPath = new(
        @"^(?:[A-Za-z]:[\\/]|\\\\)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private readonly IDeserializer _deserializer = new DeserializerBuilder()
        .WithNamingConvention(CamelCaseNamingConvention.Instance)
        .IgnoreUnmatchedProperties()
        .Build();

    public async Task<LoadedProfile> LoadAsync(
        string path,
        ProfileLoadOptions? options,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new ArgumentException("Путь к профилю не указан.", nameof(path));
        }

        var graph = await new ProfileGraphLoader().LoadAsync(path, options, cancellationToken);
        var document = new ProfileDocument();
        foreach (var layer in graph.Layers)
        {
            try
            {
                document = Merge(document, _deserializer.Deserialize<ProfileDocument>(layer.Yaml) ?? new ProfileDocument());
            }
            catch (YamlException exception)
            {
                throw new InvalidDataException($"Некорректная структура профиля в {layer.Origin}.", exception);
            }
        }
        document.SchemaVersion = graph.SchemaVersion;
        document.Includes = graph.Includes.ToList();
        document.Extends = graph.Extends.ToList();
        var profile = Map(document, graph.Variables, graph.RootPath, graph.Secrets.Select(secret => secret.EnvironmentVariable).ToArray());
        // Validate non-path scalar values too without reading secret values.
        foreach (var layer in graph.Layers)
            SecretGuard.RejectSecretReferences(layer.Yaml, graph.Secrets.Select(secret => secret.EnvironmentVariable));
        var (workspace, assets) = await ProfileWorkspaceLoader.LoadAsync(graph, cancellationToken);
        graph = graph with { Inputs = graph.Inputs.Concat(assets).ToArray() };
        var loaded = new LoadedProfile(profile, graph.SourceFiles, graph.Variables)
        {
            SourceGraph = graph,
            Workspace = workspace
        };
        var lockPath = ProfileLockFile.GetPath(graph.RootPath);
        if (options?.IgnoreLock != true && (options?.RequireLock == true || File.Exists(lockPath)))
            await ProfileLockFile.VerifyAsync(loaded, lockPath, cancellationToken);
        return loaded;
    }

    public Task<LoadedProfile> LoadAsync(string path, CancellationToken cancellationToken)
        => LoadAsync(path, null, cancellationToken);

    private static WinStateProfile Map(
        ProfileDocument document,
        IReadOnlyDictionary<string, string> variables,
        string profilePath, IReadOnlyList<string> secretNames)
    {
        var root = Path.GetDirectoryName(profilePath) ?? Environment.CurrentDirectory;
        return new WinStateProfile
        {
            SchemaVersion = document.SchemaVersion,
            Metadata = new ProfileMetadata
            {
                Name = Resolve(document.Metadata.Name, variables),
                Description = ResolveNullable(document.Metadata.Description, variables),
                Author = ResolveNullable(document.Metadata.Author, variables),
                ProfileVersion = document.Metadata.ProfileVersion ?? 1
            },
            Settings = new ProfileSettings
            {
                StrictMode = document.Settings.StrictMode ?? false,
                RemoveUnmanagedPackages = document.Settings.RemoveUnmanagedPackages ?? false,
                AllowReboot = document.Settings.AllowReboot ?? false
            },
            Environment = new EnvironmentProfileSection
            {
                User = NormalizeVariables(document.Environment.User, variables),
                Machine = NormalizeVariables(document.Environment.Machine, variables),
                UserPath = NormalizePaths(document.Environment.UserPath, variables, root, document.SchemaVersion >= 2, secretNames),
                MachinePath = NormalizePaths(document.Environment.MachinePath, variables, root, document.SchemaVersion >= 2, secretNames)
            },
            Packages = NormalizePackages(document.Packages, variables),
            Features = NormalizeFeatures(document.Features, variables),
            Includes = document.Includes.ToArray(),
            Extends = document.Extends.ToArray()
        };
    }

    private static IReadOnlyDictionary<string, string> NormalizeVariables(
        IReadOnlyDictionary<string, string> source,
        IReadOnlyDictionary<string, string> variables)
    {
        var result = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in source)
        {
            result[pair.Key.Trim()] = Resolve(pair.Value, variables);
        }

        return result;
    }

    private static IReadOnlyCollection<PathEntryProfile> NormalizePaths(
        IReadOnlyCollection<PathEntryDocument> source,
        IReadOnlyDictionary<string, string> variables,
        string root, bool overlayWins, IReadOnlyList<string> secretNames)
    {
        var result = new List<PathEntryProfile>();
        var identities = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in source)
        {
            var normalized = NormalizePath(Resolve(entry.Path, variables), root, secretNames);
            var item = new PathEntryProfile
            {
                Path = normalized,
                State = NormalizeToken(Resolve(entry.State, variables), "present"),
                Position = NormalizeToken(Resolve(entry.Position, variables), "append")
            };
            if (identities.TryGetValue(normalized, out var index))
            {
                if (overlayWins)
                    result[index] = item;
                continue;
            }
            identities[normalized] = result.Count;
            result.Add(item);
        }

        return result;
    }

    private static IReadOnlyCollection<WingetPackageProfile> NormalizePackages(
        IReadOnlyCollection<PackageDocument> source,
        IReadOnlyDictionary<string, string> variables)
    {
        var result = new Dictionary<string, WingetPackageProfile>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in source)
        {
            var id = Resolve(item.Id, variables);
            var packageSource = ResolveDefault(item.Source, variables, "winget");
            result[$"{packageSource}|{id}"] = new WingetPackageProfile
            {
                Id = id,
                State = NormalizeToken(Resolve(item.State, variables), "present"),
                Version = ResolveDefault(item.Version, variables, "latest"),
                Source = packageSource,
                Scope = NormalizeToken(Resolve(item.Scope, variables), "user"),
                AllowUpgrade = item.AllowUpgrade ?? true,
                MayRequireReboot = item.MayRequireReboot ?? false
            };
        }

        return result.Values
            .OrderBy(package => package.Id, StringComparer.OrdinalIgnoreCase)
            .ThenBy(package => package.Source, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static IReadOnlyCollection<WindowsFeatureProfile> NormalizeFeatures(
        IReadOnlyCollection<FeatureDocument> source,
        IReadOnlyDictionary<string, string> variables)
    {
        var result = new Dictionary<string, WindowsFeatureProfile>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in source)
        {
            var name = Resolve(item.Name, variables);
            result[name] = new WindowsFeatureProfile
            {
                Name = name,
                State = NormalizeToken(Resolve(item.State, variables), "enabled"),
                IncludeParents = item.IncludeParents ?? true
            };
        }

        return result.Values.OrderBy(feature => feature.Name, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private static string NormalizePath(string value, string root, IReadOnlyList<string> secretNames)
    {
        var expanded = SecretGuard.ExpandEnvironmentPath(value.Trim(), secretNames);
        if (WindowsRootedPath.IsMatch(expanded))
        {
            var windows = expanded.Replace('/', '\\');
            return windows.Length <= 3 ? windows : windows.TrimEnd('\\');
        }

        var absolute = Path.IsPathRooted(expanded) ? expanded : Path.Combine(root, expanded);
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(absolute));
    }

    private static string Resolve(string? value, IReadOnlyDictionary<string, string> variables)
        => ProfileTemplates.Expand(value ?? string.Empty, variables).Trim();

    private static string ResolveDefault(
        string? value,
        IReadOnlyDictionary<string, string> variables,
        string fallback)
        => string.IsNullOrWhiteSpace(value) ? fallback : Resolve(value, variables);

    private static string? ResolveNullable(string? value, IReadOnlyDictionary<string, string> variables)
        => value is null ? null : Resolve(value, variables);

    private static string NormalizeToken(string? value, string fallback)
        => string.IsNullOrWhiteSpace(value) ? fallback : value.Trim().ToLowerInvariant();

    private static ProfileDocument Merge(ProfileDocument baseline, ProfileDocument overlay)
        => new()
        {
            SchemaVersion = overlay.SchemaVersion != 0 ? overlay.SchemaVersion : baseline.SchemaVersion,
            Metadata = new MetadataDocument
            {
                Name = Choose(overlay.Metadata.Name, baseline.Metadata.Name),
                Description = Choose(overlay.Metadata.Description, baseline.Metadata.Description),
                Author = Choose(overlay.Metadata.Author, baseline.Metadata.Author),
                ProfileVersion = overlay.Metadata.ProfileVersion ?? baseline.Metadata.ProfileVersion
            },
            Settings = new SettingsDocument
            {
                StrictMode = overlay.Settings.StrictMode ?? baseline.Settings.StrictMode,
                RemoveUnmanagedPackages = overlay.Settings.RemoveUnmanagedPackages ?? baseline.Settings.RemoveUnmanagedPackages,
                AllowReboot = overlay.Settings.AllowReboot ?? baseline.Settings.AllowReboot
            },
            Variables = MergeDictionary(baseline.Variables, overlay.Variables),
            Environment = new EnvironmentDocument
            {
                User = MergeDictionary(baseline.Environment.User, overlay.Environment.User),
                Machine = MergeDictionary(baseline.Environment.Machine, overlay.Environment.Machine),
                UserPath = baseline.Environment.UserPath.Concat(overlay.Environment.UserPath).ToList(),
                MachinePath = baseline.Environment.MachinePath.Concat(overlay.Environment.MachinePath).ToList()
            },
            Packages = baseline.Packages.Concat(overlay.Packages).ToList(),
            Features = baseline.Features.Concat(overlay.Features).ToList(),
            Includes = overlay.Includes.ToList(),
            Extends = overlay.Extends.ToList()
        };

    private static Dictionary<string, string> MergeDictionary(
        IReadOnlyDictionary<string, string> baseline,
        IReadOnlyDictionary<string, string> overlay)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in baseline)
        {
            result[pair.Key] = pair.Value;
        }

        foreach (var pair in overlay)
        {
            result[pair.Key] = pair.Value;
        }

        return result;
    }

    private static string? Choose(string? overlay, string? baseline)
        => string.IsNullOrWhiteSpace(overlay) ? baseline : overlay;

    private sealed class ProfileDocument
    {
        public int SchemaVersion { get; set; } = 1;
        public MetadataDocument Metadata { get; set; } = new();
        public SettingsDocument Settings { get; set; } = new();
        public Dictionary<string, string> Variables { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public EnvironmentDocument Environment { get; set; } = new();
        public List<PackageDocument> Packages { get; set; } = [];
        public List<FeatureDocument> Features { get; set; } = [];
        public List<string> Includes { get; set; } = [];
        public List<string> Extends { get; set; } = [];
    }

    private sealed class MetadataDocument
    {
        public string? Name { get; set; }
        public string? Description { get; set; }
        public string? Author { get; set; }
        public int? ProfileVersion { get; set; }
    }

    private sealed class SettingsDocument
    {
        public bool? StrictMode { get; set; }
        public bool? RemoveUnmanagedPackages { get; set; }
        public bool? AllowReboot { get; set; }
    }

    private sealed class EnvironmentDocument
    {
        public Dictionary<string, string> User { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, string> Machine { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public List<PathEntryDocument> UserPath { get; set; } = [];
        public List<PathEntryDocument> MachinePath { get; set; } = [];
    }

    private sealed class PathEntryDocument
    {
        public string Path { get; set; } = string.Empty;
        public string State { get; set; } = "present";
        public string Position { get; set; } = "append";
    }

    private sealed class PackageDocument
    {
        public string Id { get; set; } = string.Empty;
        public string State { get; set; } = "present";
        public string Version { get; set; } = "latest";
        public string Source { get; set; } = "winget";
        public string Scope { get; set; } = "user";
        public bool? AllowUpgrade { get; set; }
        public bool? MayRequireReboot { get; set; }
    }

    private sealed class FeatureDocument
    {
        public string Name { get; set; } = string.Empty;
        public string State { get; set; } = "enabled";
        public bool? IncludeParents { get; set; }
    }
}
