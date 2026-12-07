using System.Runtime.InteropServices;
using WinState.Domain.Security;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;
using YamlDotNet.RepresentationModel;

namespace WinState.Core.Profiles;

public sealed record ProfileInput(string Path, string Sha256, string Kind);
public sealed record ProfileSecretReference(string Name, string EnvironmentVariable, bool Available);
public sealed record ProfileLayer(string Origin, string Yaml);
public sealed record ProfileTarget(string Os, string Architecture)
{
    public static ProfileTarget Current { get; } = new(
        OperatingSystem.IsWindows() ? "windows" : OperatingSystem.IsLinux() ? "linux" :
        OperatingSystem.IsMacOS() ? "macos" : "other",
        RuntimeInformation.OSArchitecture.ToString().ToLowerInvariant());
}

/// <summary>Единый снимок выбранного графа YAML. Значения секретов в него не попадают.</summary>
public sealed record ProfileSourceGraph(
    string RootPath,
    int SchemaVersion,
    ProfileTarget Target,
    IReadOnlyList<ProfileLayer> Layers,
    IReadOnlyList<string> SourceFiles,
    IReadOnlyList<ProfileInput> Inputs,
    IReadOnlyDictionary<string, string> Variables,
    IReadOnlyList<ProfileSecretReference> Secrets,
    IReadOnlyList<string> Includes,
    IReadOnlyList<string> Extends)
{
    public string Expand(string value)
    {
        var result = ProfileTemplates.Expand(value, Variables);
        SecretGuard.RejectSecretReferences(result, Secrets.Select(secret => secret.EnvironmentVariable));
        return result;
    }
}

public static class ProfileTemplates
{
    private static readonly Regex Pattern = new(
        @"\{\{\s*(?<braced>[A-Za-z_][A-Za-z0-9_.-]*)\s*\}\}|\$\{(?<shell>[A-Za-z_][A-Za-z0-9_.-]*)\}",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex SecretPattern = new(
        @"\{\{\s*secret[:.]|\$\{\s*secret[:.]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private const int MaxExpandedLength = 4 * 1024 * 1024;

    public static string Expand(string value, IReadOnlyDictionary<string, string> variables)
        => ExpandCore(value, name => variables.TryGetValue(name, out var replacement)
            ? replacement : throw new InvalidDataException($"Не задана переменная профиля '{name}'."));

    internal static string ExpandCore(string value, Func<string, string> resolve)
    {
        if (SecretPattern.IsMatch(value))
            throw new InvalidDataException("Секрет нельзя подставлять в сохраняемый ресурс; используйте секцию secrets.");
        var output = new StringBuilder();
        var offset = 0;
        foreach (Match match in Pattern.Matches(value))
        {
            output.Append(value, offset, match.Index - offset);
            var name = match.Groups["braced"].Success ? match.Groups["braced"].Value : match.Groups["shell"].Value;
            output.Append(resolve(name));
            if (output.Length > MaxExpandedLength)
                throw new InvalidDataException("Шаблон превышает разрешённый размер.");
            offset = match.Index + match.Length;
        }
        output.Append(value, offset, value.Length - offset);
        if (output.Length > MaxExpandedLength)
            throw new InvalidDataException("Шаблон превышает разрешённый размер.");
        var expanded = output.ToString();
        if (SecretPattern.IsMatch(expanded))
            throw new InvalidDataException("Секрет нельзя подставлять в сохраняемый ресурс.");
        SecretGuard.RejectSecretReferences(expanded);
        return expanded;
    }

    internal static Dictionary<string, string> BuildRawVariables(
        IReadOnlyDictionary<string, string> defaults, ProfileLoadOptions? options, string path)
    {
        var result = new Dictionary<string, string>(defaults, StringComparer.OrdinalIgnoreCase);
        if (options?.Environment is not null)
            foreach (var pair in options.Environment)
                if (pair.Key.StartsWith("WINSTATE_VAR_", StringComparison.OrdinalIgnoreCase) && pair.Value is not null)
                    result[pair.Key["WINSTATE_VAR_".Length..]] = pair.Value;
        if (options?.Variables is not null)
            foreach (var pair in options.Variables)
                result[pair.Key] = pair.Value;
        foreach (var pair in result)
            SecretGuard.RejectPublicValue(pair.Key, pair.Value);
        // Встроенные переменные не подменяются внешним вводом.
        result["profileFile"] = path;
        result["profileDirectory"] = Path.GetDirectoryName(path)!;
        return result;
    }

    internal sealed class Resolver(IReadOnlyDictionary<string, string> raw)
    {
        private readonly Dictionary<string, string> _resolved = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _active = new(StringComparer.OrdinalIgnoreCase);

        public string Resolve(string name)
        {
            if (_resolved.TryGetValue(name, out var value))
                return value;
            if (!raw.TryGetValue(name, out var source))
                throw new InvalidDataException($"Не задана переменная профиля '{name}'.");
            if (_active.Count >= 64 || !_active.Add(name))
                throw new InvalidDataException($"Цикл или слишком глубокая цепочка переменных: '{name}'.");
            try
            {
                value = ExpandCore(source, Resolve);
                _resolved[name] = value;
                return value;
            }
            finally { _active.Remove(name); }
        }

        public IReadOnlyDictionary<string, string> ResolveAll()
        {
            foreach (var name in raw.Keys)
                _ = Resolve(name);
            return new Dictionary<string, string>(_resolved, StringComparer.OrdinalIgnoreCase);
        }
    }
}

internal sealed class ProfileGraphLoader
{
    private const int MaxFiles = 128;
    private const int MaxSourceBytes = 4 * 1024 * 1024;
    private const int MaxTotalBytes = 32 * 1024 * 1024;
    private static readonly StringComparer PathComparer = OperatingSystem.IsWindows() ?
        StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    private static readonly Regex NamePattern = new(@"^[A-Za-z_][A-Za-z0-9_.-]*$", RegexOptions.CultureInvariant);
    private static readonly Regex EnvPattern = new(@"^[A-Za-z_][A-Za-z0-9_]*$", RegexOptions.CultureInvariant);
    private static readonly string[] ProfileFields =
    [
        "schemaVersion", "metadata", "settings", "variables", "extends", "includes",
        "modules", "overlays", "secrets", "environment", "packages", "features",
        "registry", "services", "startup", "tasks", "workspace", "windowsSettings"
    ];
    private static readonly string[] ResourceFields =
        ["metadata", "settings", "environment", "packages", "features", "registry", "services", "startup", "tasks", "workspace", "windowsSettings"];

    private readonly Dictionary<string, Source> _sources = new(PathComparer);
    private readonly HashSet<string> _active = new(PathComparer);
    private readonly List<ProfileLayer> _layers = [];
    private readonly Dictionary<string, string> _defaults = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _secretRefs = new(StringComparer.OrdinalIgnoreCase);
    private readonly ProfileTarget _target = ProfileTarget.Current;
    private int _totalBytes;
    private int _rootVersion;
    private string _rootPath = string.Empty;
    private ProfileTemplates.Resolver? _conditionVariables;

    public async Task<ProfileSourceGraph> LoadAsync(string path, ProfileLoadOptions? options, CancellationToken token)
    {
        _rootPath = Path.GetFullPath(path);
        var root = await ReadAsync(_rootPath, token);
        _rootVersion = Version(root.Mapping, 1);
        var rootDefaults = StringMap(Get(root.Mapping, "variables"), "variables");
        _conditionVariables = new ProfileTemplates.Resolver(ProfileTemplates.BuildRawVariables(rootDefaults, options, _rootPath));
        await VisitAsync(_rootPath, token);
        var variables = new ProfileTemplates.Resolver(ProfileTemplates.BuildRawVariables(_defaults, options, _rootPath)).ResolveAll();
        foreach (var pair in variables)
        {
            if (_secretRefs.ContainsKey(pair.Key) || _secretRefs.Values.Contains(pair.Key, StringComparer.OrdinalIgnoreCase))
                throw new InvalidDataException("Публичная переменная конфликтует со ссылкой secrets.");
            SecretGuard.RejectSecretReferences(pair.Value, _secretRefs.Values);
        }
        var environment = options?.Environment;
        var secrets = _secretRefs.OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase)
            .Select(pair => new ProfileSecretReference(pair.Key, pair.Value,
                environment is null ? !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(pair.Value)) :
                environment.Any(item => string.Equals(item.Key, pair.Value, OperatingSystem.IsWindows() ?
                    StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal) && !string.IsNullOrEmpty(item.Value))))
            .ToArray();
        if (options?.AllowMissingSecrets != true && secrets.Any(secret => !secret.Available))
            throw new InvalidDataException("Отсутствуют обязательные ссылки на секреты: " +
                string.Join(", ", secrets.Where(secret => !secret.Available).Select(secret => secret.Name)));
        var sources = _sources.Values.ToArray();
        return new ProfileSourceGraph(_rootPath, _rootVersion, _target, _layers.ToArray(),
            sources.Select(source => source.Path).ToArray(),
            sources.Select(source => new ProfileInput(Relative(source.Path), source.Hash, "yaml"))
                .OrderBy(item => item.Path, StringComparer.Ordinal).ToArray(),
            variables, secrets, Strings(Get(root.Mapping, "includes"), "includes").ToArray(),
            Strings(Get(root.Mapping, "extends"), "extends").ToArray());
    }

    private async Task VisitAsync(string path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (_active.Count >= 32 || !_active.Add(path))
            throw new InvalidDataException($"Обнаружен цикл или слишком глубокий граф includes/extends/modules: {path}");
        try
        {
            var source = await ReadAsync(path, token);
            var mapping = source.Mapping;
            var version = Version(mapping, _rootVersion);
            if (_rootVersion == 1 && version != 1)
                throw new InvalidDataException("Профиль схемы 1 не может подключать модуль схемы 2.");
            ValidateLayer(mapping, version, false);
            foreach (var reference in Strings(Get(mapping, "extends"), "extends")
                .Concat(Strings(Get(mapping, "includes"), "includes")))
                await VisitAsync(ResolveReference(path, reference), token);
            if (version == 2)
                foreach (var module in Sequence(Get(mapping, "modules"), "modules"))
                {
                    var record = Mapping(module, "modules[]");
                    Keys(record, ["path", "when"], "modules[]");
                    var reference = Scalar(Get(record, "path"), "modules[].path");
                    if (Matches(Get(record, "when")))
                        await VisitAsync(ResolveReference(path, reference), token);
                }
            foreach (var pair in StringMap(Get(mapping, "variables"), "variables"))
                _defaults[pair.Key] = pair.Value;
            if (Get(mapping, "secrets") is { } secrets)
                ReadSecrets(Mapping(secrets, "secrets"));
            // Один снимок используется и для основного профиля, и для System Control/Workspace.
            AddLayer(path, mapping);
            if (version == 2)
            {
                var index = 0;
                foreach (var overlay in Sequence(Get(mapping, "overlays"), "overlays"))
                {
                    var record = Mapping(overlay, "overlays[]");
                    Keys(record, ["when", "apply"], "overlays[]");
                    var body = Mapping(Get(record, "apply"), "overlays[].apply");
                    ValidateLayer(body, version, true);
                    if (Matches(Get(record, "when")))
                        AddLayer(path + $"#overlay-{index}", body);
                    index++;
                }
            }
        }
        finally { _active.Remove(path); }
    }

    private void ReadSecrets(YamlMappingNode node)
    {
        foreach (var pair in node.Children)
        {
            var name = Scalar(pair.Key, "secrets.name");
            var reference = Scalar(pair.Value, "secrets." + name);
            if (!NamePattern.IsMatch(name) || !reference.StartsWith("env:", StringComparison.Ordinal)
                || !EnvPattern.IsMatch(reference[4..]) || reference[4..].StartsWith("WINSTATE_VAR_", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Ссылка secrets должна иметь форму alias: env:VARIABLE (не WINSTATE_VAR_*).");
            _secretRefs[name] = reference[4..];
        }
    }

    private bool Matches(YamlNode? node)
    {
        if (node is null)
            return true;
        var condition = Mapping(node, "when");
        Keys(condition, ["os", "arch", "variables"], "when");
        var os = Get(condition, "os") is { } operatingSystem ? Scalar(operatingSystem, "when.os") : null;
        var arch = Get(condition, "arch") is { } architecture ? Scalar(architecture, "when.arch") : null;
        if (os is not (null or "windows" or "linux" or "macos" or "other"))
            throw new InvalidDataException("when.os: windows, linux, macos или other.");
        if (arch is not (null or "x64" or "arm64" or "x86" or "arm"))
            throw new InvalidDataException("when.arch: x64, arm64, x86 или arm.");
        var expected = StringMap(Get(condition, "variables"), "when.variables");
        if ((os is not null && os != _target.Os) || (arch is not null && arch != _target.Architecture))
            return false;
        return expected.All(pair => string.Equals(_conditionVariables!.Resolve(pair.Key),
            pair.Value, StringComparison.Ordinal));
    }

    private void AddLayer(string origin, YamlMappingNode mapping)
    {
        if (_layers.Count >= 512)
            throw new InvalidDataException("Слишком много слоёв профиля.");
        // Метаданные графа не передаются десериализаторам провайдеров.
        var body = new YamlMappingNode();
        foreach (var item in mapping.Children)
            if (ResourceFields.Contains(Scalar(item.Key, "key"), StringComparer.Ordinal))
                body.Add(CloneBlock(item.Key), CloneBlock(item.Value));
        using var writer = new StringWriter(System.Globalization.CultureInfo.InvariantCulture);
        new YamlStream(new YamlDocument(body)).Save(writer, true);
        _layers.Add(new ProfileLayer(RelativeOrigin(origin), writer.ToString()));
    }

    // Re-emit a bounded, acyclic copy. RepresentationModel can preserve flow style
    // inconsistently when detached nodes are put in another document.
    private static YamlNode CloneBlock(YamlNode node)
    {
        if (node is YamlMappingNode map)
        {
            var copy = new YamlMappingNode { Style = MappingStyle.Block, Tag = map.Tag };
            foreach (var pair in map.Children)
                copy.Add(CloneBlock(pair.Key), CloneBlock(pair.Value));
            return copy;
        }
        if (node is YamlSequenceNode sequence)
        {
            var copy = new YamlSequenceNode { Style = SequenceStyle.Block, Tag = sequence.Tag };
            foreach (var item in sequence.Children)
                copy.Add(CloneBlock(item));
            return copy;
        }
        var scalar = (YamlScalarNode)node;
        return new YamlScalarNode(scalar.Value!) { Style = scalar.Style, Tag = scalar.Tag };
    }

    private string RelativeOrigin(string origin)
    {
        var index = origin.LastIndexOf("#overlay-", StringComparison.Ordinal);
        return index < 0 ? Relative(origin) : Relative(origin[..index]) + origin[index..];
    }

    private string Relative(string path)
        => Path.GetRelativePath(Path.GetDirectoryName(_rootPath)!, path).Replace('\\', '/');

    private string ResolveReference(string owner, string reference)
    {
        if (string.IsNullOrWhiteSpace(reference))
            throw new InvalidDataException("Пустая ссылка на модуль.");
        var expanded = _rootVersion == 2
            ? ProfileTemplates.ExpandCore(reference, _conditionVariables!.Resolve)
            : SecretGuard.ExpandEnvironmentPath(reference.Trim());
        var full = Path.GetFullPath(Path.IsPathRooted(expanded) ? expanded :
            Path.Combine(Path.GetDirectoryName(owner)!, expanded));
        if (_rootVersion == 2)
        {
            var relative = Path.GetRelativePath(Path.GetDirectoryName(_rootPath)!, full);
            if (Path.IsPathRooted(relative) || relative == ".." ||
                relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                throw new InvalidDataException("Модуль схемы 2 должен находиться внутри каталога корневого профиля.");
        }
        return full;
    }

    // Portable bundles inspect every branch, not just the current platform/variables.
    // No resolution of environment variables, secrets, or local target paths takes place here.
    internal static PortableYamlReferences InspectPortableYaml(byte[] bytes, int fallbackVersion)
    {
        if (bytes.Length > MaxSourceBytes)
            throw new InvalidDataException("YAML превышает лимит 4 МиБ.");
        try
        {
            using var reader = new StreamReader(new MemoryStream(bytes), Encoding.UTF8, true);
            var yaml = new YamlStream();
            yaml.Load(reader);
            if (yaml.Documents.Count != 1)
                throw new InvalidDataException("Ожидается один YAML-документ.");
            var mapping = Mapping(yaml.Documents[0].RootNode, "profile");
            var budget = 100000;
            CheckTree(mapping, new HashSet<YamlNode>(ReferenceEqualityComparer.Instance), 0, ref budget);
            var version = Version(mapping, fallbackVersion);
            ValidateLayer(mapping, version, false);
            var modules = Strings(Get(mapping, "extends"), "extends")
                .Concat(Strings(Get(mapping, "includes"), "includes")).ToList();
            var assets = new List<string>();
            void ReadAssets(YamlMappingNode layer)
            {
                if (Get(layer, "workspace") is not { } work) return;
                foreach (var node in Sequence(Get(Mapping(work, "workspace"), "files"), "workspace.files"))
                    if (Get(Mapping(node, "workspace.files[]"), "source") is { } source)
                        assets.Add(Scalar(source, "workspace.files[].source"));
            }
            if (version == 2)
            {
                foreach (var node in Sequence(Get(mapping, "modules"), "modules"))
                {
                    var module = Mapping(node, "modules[]");
                    Keys(module, ["path", "when"], "modules[]");
                    modules.Add(Scalar(Get(module, "path"), "modules[].path"));
                }
                ReadAssets(mapping);
                foreach (var node in Sequence(Get(mapping, "overlays"), "overlays"))
                {
                    var overlay = Mapping(node, "overlays[]");
                    Keys(overlay, ["when", "apply"], "overlays[]");
                    var body = Mapping(Get(overlay, "apply"), "overlays[].apply");
                    ValidateLayer(body, version, true);
                    ReadAssets(body);
                }
            }
            return new(version, modules, assets);
        }
        catch (YamlException exception)
        {
            throw new InvalidDataException($"Некорректный YAML (строка {exception.Start.Line}).", exception);
        }
    }

    private async Task<Source> ReadAsync(string path, CancellationToken token)
    {
        if (_sources.TryGetValue(path, out var source))
            return source;
        SafePaths.RejectLinks(path);
        var info = new FileInfo(path);
        if (!info.Exists)
            throw new FileNotFoundException("Профиль или модуль не найден.", path);
        if (_sources.Count >= MaxFiles || info.Length > MaxSourceBytes)
            throw new InvalidDataException("Превышен лимит количества или размера исходных YAML.");
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length > MaxSourceBytes) throw new InvalidDataException("YAML превышает разрешённый размер.");
        var bytes = new byte[(int)stream.Length];
        await stream.ReadExactlyAsync(bytes, token);
        if (stream.ReadByte() != -1) throw new IOException("YAML изменился при чтении.");
        _totalBytes += bytes.Length;
        if (bytes.Length > MaxSourceBytes || _totalBytes > MaxTotalBytes)
            throw new InvalidDataException("Превышен суммарный размер исходных YAML.");
        try
        {
            using var reader = new StreamReader(new MemoryStream(bytes), Encoding.UTF8, true);
            var yaml = new YamlStream();
            yaml.Load(reader);
            if (yaml.Documents.Count != 1)
                throw new InvalidDataException("Ожидается один YAML-документ.");
            var mapping = Mapping(yaml.Documents[0].RootNode, "profile");
            var budget = 100000;
            CheckTree(mapping, new HashSet<YamlNode>(ReferenceEqualityComparer.Instance), 0, ref budget);
            source = new Source(path, Convert.ToHexString(SHA256.HashData(bytes)), mapping);
            _sources.Add(path, source);
            return source;
        }
        catch (YamlException exception)
        {
            throw new InvalidDataException($"Некорректный YAML в '{path}' (строка {exception.Start.Line}).", exception);
        }
    }

    private static void CheckTree(YamlNode node, HashSet<YamlNode> active, int depth, ref int budget)
    {
        if (--budget < 0 || depth > 64 || !active.Add(node))
            throw new InvalidDataException("Слишком сложный YAML или цикл aliases.");
        if (node is YamlMappingNode map)
        {
            var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var pair in map.Children)
            {
                if (!keys.Add(Scalar(pair.Key, "key")))
                    throw new InvalidDataException("Дублирующийся ключ YAML.");
                CheckTree(pair.Value, active, depth + 1, ref budget);
            }
        }
        else if (node is YamlSequenceNode seq)
            foreach (var item in seq.Children)
                CheckTree(item, active, depth + 1, ref budget);
        else if (node is not YamlScalarNode)
            throw new InvalidDataException("Неподдерживаемый YAML node.");
        active.Remove(node);
    }

    private static int Version(YamlMappingNode mapping, int fallback)
    {
        if (Get(mapping, "schemaVersion") is not { } node)
            return fallback;
        if (!int.TryParse(Scalar(node, "schemaVersion"), out var version) || version is not (1 or 2))
            throw new InvalidDataException("Поддерживаются только schemaVersion 1 и 2.");
        return version;
    }

    private static void ValidateLayer(YamlMappingNode map, int version, bool overlay)
    {
        if (version == 1)
        {
            if (new[] { "modules", "overlays", "secrets", "workspace", "windowsSettings" }.Any(key => Get(map, key) is not null))
                throw new InvalidDataException("modules/overlays/secrets/workspace/windowsSettings требуют schemaVersion: 2.");
            return;
        }
        Keys(map, overlay ? ResourceFields : ProfileFields, "profile");
        ValidateMap(Get(map, "metadata"), ["name", "description", "author", "profileVersion"], "metadata");
        ValidateMap(Get(map, "settings"), ["strictMode", "removeUnmanagedPackages", "allowReboot"], "settings");
        if (Get(map, "environment") is { } env)
        {
            var environment = Mapping(env, "environment");
            Keys(environment, ["user", "machine", "userPath", "machinePath"], "environment");
            _ = StringMap(Get(environment, "user"), "environment.user");
            _ = StringMap(Get(environment, "machine"), "environment.machine");
            ValidateSequence(Get(environment, "userPath"), ["path", "state", "position"], "userPath");
            ValidateSequence(Get(environment, "machinePath"), ["path", "state", "position"], "machinePath");
        }
        ValidateSequence(Get(map, "packages"), ["id", "state", "version", "source", "scope", "allowUpgrade", "mayRequireReboot"], "packages");
        ValidateSequence(Get(map, "features"), ["name", "state", "includeParents"], "features");
        ValidateSequence(Get(map, "registry"), ["hive", "path", "name", "state", "type", "value", "dependsOn"], "registry");
        ValidateSequence(Get(map, "services"), ["name", "state", "startMode", "dependsOn"], "services");
        ValidateSequence(Get(map, "startup"), ["name", "scope", "state", "command", "dependsOn"], "startup");
        ValidateSequence(Get(map, "tasks"), ["name", "state", "schedule", "time", "runLevel", "command", "arguments", "dependsOn"], "tasks");
        if (Get(map, "windowsSettings") is { } settings)
        {
            var windows = Mapping(settings, "windowsSettings");
            Keys(windows, ["power", "network", "terminal", "fonts"], "windowsSettings");
            ValidateMap(Get(windows, "power"), ["activeScheme"], "windowsSettings.power");
            ValidateSequence(Get(windows, "network"), ["adapterId", "family", "metric"], "windowsSettings.network");
            ValidateSequence(Get(windows, "terminal"), ["id", "shell", "fontFace", "fontSize"], "windowsSettings.terminal");
            ValidateSequence(Get(windows, "fonts"), ["name"], "windowsSettings.fonts");
        }
        if (Get(map, "workspace") is { } work)
        {
            var workspace = Mapping(work, "workspace");
            Keys(workspace, ["git", "powerShellModules", "directories", "files"], "workspace");
            ValidateSequence(Get(workspace, "git"), ["key", "value", "state"], "workspace.git");
            ValidateSequence(Get(workspace, "powerShellModules"), ["name", "minimumVersion", "repository", "state"], "workspace.powerShellModules");
            ValidateSequence(Get(workspace, "directories"), ["path", "state"], "workspace.directories");
            ValidateSequence(Get(workspace, "files"), ["path", "state", "content", "source", "encoding", "template"], "workspace.files");
        }
    }

    private static void ValidateMap(YamlNode? node, string[] keys, string label)
    {
        if (node is not null)
            Keys(Mapping(node, label), keys, label);
    }
    private static void ValidateSequence(YamlNode? node, string[] keys, string label)
    {
        foreach (var item in Sequence(node, label))
            Keys(Mapping(item, label), keys, label);
    }

    private static void Keys(YamlMappingNode map, string[] keys, string label)
    {
        foreach (var key in map.Children.Keys)
            if (!keys.Contains(Scalar(key, label), StringComparer.Ordinal))
                throw new InvalidDataException($"Неизвестное поле {label}.{Scalar(key, label)}.");
    }

    private static YamlNode? Get(YamlMappingNode map, string key)
        => map.Children.TryGetValue(new YamlScalarNode(key), out var value) ? value : null;

    private static YamlMappingNode Mapping(YamlNode? node, string label)
        => node as YamlMappingNode ?? throw new InvalidDataException($"{label}: ожидался YAML mapping.");

    private static string Scalar(YamlNode? node, string label)
        => node is YamlScalarNode scalar && scalar.Value is not null ? scalar.Value
            : throw new InvalidDataException($"{label}: ожидалось скалярное значение.");

    private static IReadOnlyList<YamlNode> Sequence(YamlNode? node, string label)
        => node is null ? [] : node is YamlSequenceNode seq ? seq.Children.ToArray()
            : throw new InvalidDataException($"{label}: ожидался список.");

    private static IEnumerable<string> Strings(YamlNode? node, string label)
        => Sequence(node, label).Select(item => Scalar(item, label));

    private static Dictionary<string, string> StringMap(YamlNode? node, string label)
        => node is null ? new(StringComparer.OrdinalIgnoreCase) :
            Mapping(node, label).Children.ToDictionary(pair => Scalar(pair.Key, label),
                pair => Scalar(pair.Value, label), StringComparer.OrdinalIgnoreCase);

    private sealed record Source(string Path, string Hash, YamlMappingNode Mapping);
}
