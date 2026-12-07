using System.IO.Compression;
using System.Text;
using WinState.Domain.Security;
using System.Text.Json;
using System.Text.Json.Serialization;
using WinState.Core.Profiles;

namespace WinState.App;

public sealed record BundleFile([property: JsonRequired] string Path, [property: JsonRequired] string Kind,
    [property: JsonRequired] long SizeBytes, [property: JsonRequired] string Sha256);
public sealed record BundleManifest([property: JsonRequired] int SchemaVersion, [property: JsonRequired] string Product,
    [property: JsonRequired] string RootProfile, [property: JsonRequired] IReadOnlyList<BundleFile> Files);

/// <summary>Portable source graph, not a machine snapshot. No provider, network or apply is invoked.</summary>
public static class PortableBundle
{
    private const int MaxFiles = 256;
    private const int MaxYamlFiles = 128;
    private const int MaxFile = 16 * 1024 * 1024;
    private const int MaxTotal = 96 * 1024 * 1024;
    private const int MaxArchive = MaxTotal + 4 * 1024 * 1024;
    private const int MaxManifest = 1024 * 1024;
    private static readonly JsonSerializerOptions ManifestJson = new(SnapshotFiles.JsonOptions)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    private sealed record Payload(BundleManifest Manifest, Dictionary<string, byte[]> Files);

    public static async Task<BundleManifest> PackAsync(string profilePath, string archivePath, CancellationToken token)
    {
        var root = Path.GetFullPath(profilePath);
        var directory = Path.GetDirectoryName(root)!;
        archivePath = Path.GetFullPath(archivePath);
        SnapshotFiles.RequireNew(archivePath);
        var payload = await CollectAsync(Path.GetFileName(root),
            async (path, ct) => await ReadDiskAsync(Path.Combine(directory, path), MaxFile, ct), token);
        Directory.CreateDirectory(Path.GetDirectoryName(archivePath)!);
        SnapshotFiles.RejectLinks(archivePath);
        var temporary = archivePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        var owned = false;
        try
        {
            await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                owned = true;
                using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
                {
                    await AddAsync(zip, "manifest.json", JsonSerializer.SerializeToUtf8Bytes(payload.Manifest, ManifestJson), token);
                    foreach (var file in payload.Manifest.Files)
                        await AddAsync(zip, "profile/" + file.Path, payload.Files[file.Path], token);
                }
                stream.Flush(flushToDisk: true);
            }
            token.ThrowIfCancellationRequested();
            SnapshotFiles.RequireNew(archivePath);
            File.Move(temporary, archivePath, overwrite: false);
            owned = false;
            return payload.Manifest;
        }
        finally { if (owned) File.Delete(temporary); }
    }

    public static async Task<BundleManifest> VerifyAsync(string archivePath, CancellationToken token)
        => (await ReadBundleAsync(archivePath, token)).Manifest;

    public static async Task<string> UnpackAsync(string archivePath, string destination, CancellationToken token)
    {
        destination = Path.TrimEndingDirectorySeparator(Path.GetFullPath(destination));
        SnapshotFiles.RequireNew(destination);
        // Verify all entries and the dependency closure before writing anything.
        var payload = await ReadBundleAsync(archivePath, token);
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        SnapshotFiles.RejectLinks(destination);
        var temporary = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        SnapshotFiles.RequireNew(temporary);
        Directory.CreateDirectory(temporary);
        try
        {
            foreach (var file in payload.Manifest.Files)
            {
                token.ThrowIfCancellationRequested();
                var path = Path.Combine(temporary, file.Path);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                SnapshotFiles.RejectLinks(path);
                await using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                await stream.WriteAsync(payload.Files[file.Path], token);
                stream.Flush(flushToDisk: true);
            }
            token.ThrowIfCancellationRequested();
            SnapshotFiles.RequireNew(destination);
            Directory.Move(temporary, destination);
            return Path.Combine(destination, payload.Manifest.RootProfile);
        }
        finally
        {
            if (Directory.Exists(temporary)) Directory.Delete(temporary, recursive: true);
        }
    }

    private static async Task<Payload> CollectAsync(string root, Func<string, CancellationToken, Task<byte[]>> read,
        CancellationToken token)
    {
        ValidatePath(root);
        if (root.Contains('/') || !IsYaml(root))
            throw new InvalidDataException("Корневой профиль должен быть файлом .yaml или .yml.");
        var files = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        var kinds = new Dictionary<string, string>(StringComparer.Ordinal);
        var spellings = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var active = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var parsed = new HashSet<string>(StringComparer.Ordinal);
        long total = 0, yamlTotal = 0, assetTotal = 0;
        var yamlCount = 0;
        var rootVersion = 1;

        async Task<byte[]> Add(string path, string kind)
        {
            token.ThrowIfCancellationRequested();
            ValidatePath(path);
            if (files.TryGetValue(path, out var existing))
            {
                if (kinds[path] != kind) throw new InvalidDataException("Один файл имеет разные роли в комплекте.");
                return existing;
            }
            if (files.Count >= MaxFiles || !spellings.Add(path))
                throw new InvalidDataException("Слишком много файлов или конфликт регистра имён.");
            var bytes = await read(path, token);
            if (SecretGuard.LooksSensitiveValue(Encoding.UTF8.GetString(bytes)))
                throw new InvalidDataException("Комплект содержит формат потенциального секрета; значение не выводится.");
            total += bytes.Length;
            if (kind == "yaml") yamlTotal += bytes.Length;
            else assetTotal += bytes.Length;
            if (bytes.Length > MaxFile || total > MaxTotal || yamlTotal > 32 * 1024 * 1024 ||
                assetTotal > 64 * 1024 * 1024)
                throw new InvalidDataException("Превышен размер комплекта.");
            files.Add(path, bytes);
            kinds.Add(path, kind);
            return bytes;
        }

        async Task Visit(string path, bool isRoot = false)
        {
            if (parsed.Contains(path)) return;
            if (active.Count >= 32 || !active.Add(path))
                throw new InvalidDataException("Цикл или слишком глубокий граф комплекта.");
            if (++yamlCount > MaxYamlFiles || !IsYaml(path))
                throw new InvalidDataException("Модуль должен быть YAML; максимум 128 исходных YAML.");
            try
            {
                var references = ProfileEngine.InspectPortableYaml(await Add(path, "yaml"), rootVersion);
                if (isRoot) rootVersion = references.SchemaVersion;
                if (rootVersion == 1 && references.SchemaVersion != 1)
                    throw new InvalidDataException("Профиль схемы 1 не может подключать схему 2.");
                foreach (var module in references.Modules)
                    await Visit(Resolve(path, module, relativeToRoot: false));
                foreach (var source in references.WorkspaceSources)
                    _ = await Add(Resolve(path, source, relativeToRoot: true), "workspace-source");
                parsed.Add(path);
            }
            finally { active.Remove(path); }
        }
        await Visit(root, true);
        // Windows treats directory casing as identical and cannot represent file/directory conflicts.
        ValidateTree(files.Keys);
        var entries = files.OrderBy(pair => pair.Key, StringComparer.Ordinal)
            .Select(pair => new BundleFile(pair.Key, kinds[pair.Key], pair.Value.LongLength, SnapshotFiles.Sha256(pair.Value))).ToArray();
        return new(new BundleManifest(1, "WinState", root, entries), files);
    }

    private static async Task<Payload> ReadBundleAsync(string path, CancellationToken token)
    {
        SnapshotFiles.RejectLinks(path);
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length > MaxArchive) throw new InvalidDataException("ZIP превышает лимит комплекта.");
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
        if (zip.Entries.Count is < 2 or > MaxFiles + 1)
            throw new InvalidDataException("Некорректное количество ZIP-записей.");
        var entries = new Dictionary<string, ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in zip.Entries)
        {
            ValidatePath(entry.FullName, 248);
            var unixType = (entry.ExternalAttributes >> 16) & 0xF000;
            if (unixType is not (0 or 0x8000) || (entry.ExternalAttributes & 0x410) != 0 ||
                !entries.TryAdd(entry.FullName, entry))
                throw new InvalidDataException("Недопустимая ZIP-запись: дубликат, ссылка, каталог или специальный файл.");
        }
        ValidateTree(entries.Keys);
        if (!entries.TryGetValue("manifest.json", out var manifestEntry) || manifestEntry.FullName != "manifest.json")
            throw new InvalidDataException("Манифест комплекта отсутствует.");
        using var json = JsonDocument.Parse(await ReadEntryAsync(manifestEntry, MaxManifest, token));
        CheckJson(json.RootElement);
        var manifest = json.RootElement.Deserialize<BundleManifest>(ManifestJson);
        if (manifest is null || manifest.SchemaVersion != 1 || manifest.Product != "WinState" ||
            manifest.RootProfile is null || manifest.Files is null ||
            manifest.Files.Count != entries.Count - 1)
            throw new InvalidDataException("Неподдерживаемый манифест комплекта.");

        var files = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long total = 0;
        foreach (var file in manifest.Files)
        {
            token.ThrowIfCancellationRequested();
            if (file is null || file.Path is null || file.Kind is not ("yaml" or "workspace-source") ||
                !IsDigest(file.Sha256) || file.SizeBytes < 0 || file.SizeBytes > MaxFile)
                throw new InvalidDataException("Некорректная запись манифеста.");
            ValidatePath(file.Path);
            if (!names.Add(file.Path) || !entries.TryGetValue("profile/" + file.Path, out var entry) ||
                entry.FullName != "profile/" + file.Path || entry.Length != file.SizeBytes)
                throw new InvalidDataException("ZIP не соответствует манифесту.");
            total += file.SizeBytes;
            if (total > MaxTotal) throw new InvalidDataException("Превышен суммарный размер комплекта.");
            var bytes = await ReadEntryAsync(entry, MaxFile, token);
            if (!SnapshotFiles.Sha256(bytes).Equals(file.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("SHA-256 не совпадает: " + file.Path);
            files.Add(file.Path, bytes);
        }
        // Verify independently that no dependency (including inactive modules) is missing,
        // outside the bundle, or accompanied by unexpected/unreferenced payloads.
        var closure = await CollectAsync(manifest.RootProfile, (name, _) => Task.FromResult(
            files.TryGetValue(name, out var bytes) ? bytes : throw new InvalidDataException("Нет зависимости: " + name)), token);
        if (closure.Manifest.Files.Count != manifest.Files.Count ||
            !closure.Manifest.Files.SequenceEqual(manifest.Files
                .Select(file => file with { Sha256 = file.Sha256.ToLowerInvariant() })
                .OrderBy(file => file.Path, StringComparer.Ordinal)))
            throw new InvalidDataException("Состав комплекта не соответствует графу профиля.");
        return closure;
    }

    private static void CheckJson(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var property in element.EnumerateObject())
            {
                if (!names.Add(property.Name)) throw new InvalidDataException("Дублирующееся поле манифеста.");
                CheckJson(property.Value);
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
            foreach (var item in element.EnumerateArray()) CheckJson(item);
    }

    internal static bool IsDigest(string? hash) => hash is { Length: 64 } && hash.All(Uri.IsHexDigit);

    private static bool IsYaml(string path) => path.EndsWith(".yaml", StringComparison.OrdinalIgnoreCase) ||
        path.EndsWith(".yml", StringComparison.OrdinalIgnoreCase);

    private static string Resolve(string owner, string reference, bool relativeToRoot)
    {
        // Literal forward-slash paths only. No variable expansion, drive names, UNC or alternate streams.
        if (string.IsNullOrEmpty(reference) || reference.StartsWith('/') || reference.Contains('\\'))
            throw new InvalidDataException("В комплекте допустимы только буквальные относительные пути с '/'.");
        var parts = relativeToRoot ? new List<string>() : owner.Split('/').SkipLast(1).ToList();
        foreach (var part in reference.Split('/'))
        {
            if (part == ".") continue;
            if (part == "..")
            {
                if (parts.Count == 0) throw new InvalidDataException("Зависимость выходит за пределы профиля.");
                parts.RemoveAt(parts.Count - 1);
                continue;
            }
            ValidateSegment(part);
            parts.Add(part);
        }
        var result = string.Join("/", parts);
        ValidatePath(result);
        return result;
    }

    private static void ValidatePath(string path, int maxLength = 240)
    {
        if (path.Length == 0 || path.Length > maxLength) throw new InvalidDataException("Некорректная длина пути комплекта.");
        foreach (var part in path.Split('/')) ValidateSegment(part);
        if (path.EndsWith(".lock.json", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Lock-файлы не переносятся между машинами.");
    }

    private static void ValidateSegment(string part)
    {
        if (part.Length is 0 or > 100 || part is "." or ".." || part.EndsWith('.') ||
            part.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('.' or '_' or '-')))
            throw new InvalidDataException("Имя файла комплекта должно состоять из ASCII букв, цифр, '.', '_' или '-'.");
        var stem = part.Split('.')[0].ToUpperInvariant();
        if (stem is "CON" or "PRN" or "AUX" or "NUL" ||
            (stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal) || stem.StartsWith("LPT", StringComparison.Ordinal)) &&
             char.IsAsciiDigit(stem[3])))
            throw new InvalidDataException("Зарезервированное имя Windows.");
    }

    private static void ValidateTree(IEnumerable<string> paths)
    {
        var tree = new Dictionary<string, (string Name, bool File)>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in paths)
        {
            var segments = path.Split('/');
            for (var i = 1; i <= segments.Length; i++)
            {
                var prefix = string.Join("/", segments.Take(i));
                var isFile = i == segments.Length;
                if (tree.TryGetValue(prefix, out var old) && (old.Name != prefix || old.File || isFile))
                    throw new InvalidDataException("Конфликт имён файлов или каталогов в комплекте.");
                tree[prefix] = (prefix, isFile);
            }
        }
    }

    private static async Task<byte[]> ReadDiskAsync(string path, int limit, CancellationToken token)
    {
        SnapshotFiles.RejectLinks(path);
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        return await ReadBoundedAsync(stream, stream.Length, limit, token);
    }

    private static async Task<byte[]> ReadEntryAsync(ZipArchiveEntry entry, int limit, CancellationToken token)
    {
        await using var stream = entry.Open();
        return await ReadBoundedAsync(stream, entry.Length, limit, token);
    }

    private static async Task<byte[]> ReadBoundedAsync(Stream stream, long length, int limit, CancellationToken token)
    {
        if (length < 0 || length > limit) throw new InvalidDataException("Файл превышает лимит комплекта.");
        var bytes = new byte[(int)length];
        await stream.ReadExactlyAsync(bytes, token);
        if (stream.ReadByte() != -1) throw new InvalidDataException("Фактический размер файла не совпадает.");
        return bytes;
    }

    private static async Task AddAsync(ZipArchive zip, string name, byte[] bytes, CancellationToken token)
    {
        var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
        await using var stream = entry.Open();
        await stream.WriteAsync(bytes, token);
    }
}
