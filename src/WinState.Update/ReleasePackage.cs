using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using WinState.Domain.Security;

namespace WinState.Update;

public sealed record ReleasePackageMarker(int SchemaVersion, string Product, string Version,
    string Runtime, string Repository, string SourceCommit, bool AuthenticodeSigned);

internal sealed record PayloadFile(string Path, long SizeBytes, string Sha256);

internal static class ReleasePackage
{
    internal const long MaxArchive = 256L * 1024 * 1024;
    private const long MaxFile = 128L * 1024 * 1024;
    private const long MaxExpanded = 512L * 1024 * 1024;
    private const int MaxEntries = 2048;
    private static readonly string[] Preserved = [".winstate", "profiles", "logs", "updates", "backups", "cache"];
    private static readonly string[] Required = ["winstate.exe", "winstate.dll", "winstate.deps.json",
        "winstate.release.json", "winstate.sbom.json"];
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    internal static string ParseChecksum(string content, string expectedName)
    {
        var lines = content.Trim().Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        if (lines.Length != 1)
            throw new InvalidDataException("Ожидается ровно одна строка SHA-256.");
        var parts = lines[0].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 2 || parts[0].Length != 64 || !parts[0].All(Uri.IsHexDigit) ||
            !string.Equals(parts[1], expectedName, StringComparison.Ordinal))
            throw new InvalidDataException("SHA-256 должен относиться к точному имени ZIP.");
        return parts[0].ToLowerInvariant();
    }

    internal static async Task<string> HashAsync(string path, CancellationToken token)
    {
        SafePaths.RejectLinks(path);
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length > MaxArchive) throw new InvalidDataException("Превышен размер файла.");
        return Convert.ToHexString(await SHA256.HashDataAsync(stream, token)).ToLowerInvariant();
    }

    internal static async Task<IReadOnlyList<PayloadFile>> ExtractAsync(string archivePath, string destination,
        string version, string runtime, string sourceCommit, string expectedHash, CancellationToken token)
    {
        SafePaths.RejectLinks(archivePath);
        SafePaths.RequireNew(destination);
        await using var stream = new FileStream(archivePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length > MaxArchive) throw new InvalidDataException("Релизный ZIP слишком большой.");
        var hash = Convert.ToHexString(await SHA256.HashDataAsync(stream, token)).ToLowerInvariant();
        if (!hash.Equals(expectedHash, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("ZIP изменился после проверки подписи.");
        stream.Position = 0;
        using var archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
        if (archive.Entries.Count is 0 or > MaxEntries) throw new InvalidDataException("Некорректное количество ZIP-записей.");
        var tree = new Dictionary<string, (string Path, bool IsFile)>(StringComparer.OrdinalIgnoreCase);
        var entryPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var files = new Dictionary<string, ZipArchiveEntry>(StringComparer.Ordinal);
        long total = 0;
        foreach (var entry in archive.Entries)
        {
            token.ThrowIfCancellationRequested();
            var name = entry.FullName.Replace('\\', '/');
            var isDirectory = name.EndsWith('/');
            var path = SafePaths.ValidateArchivePath(isDirectory ? name[..^1] : name);
            var unixType = (entry.ExternalAttributes >> 16) & 0xF000;
            if (!entryPaths.Add(path) || unixType is not (0 or 0x8000 or 0x4000) ||
                (unixType == 0x4000 && !isDirectory) || (unixType == 0x8000 && isDirectory) ||
                (entry.ExternalAttributes & (int)FileAttributes.ReparsePoint) != 0 ||
                ((entry.ExternalAttributes & (int)FileAttributes.Directory) != 0 && !isDirectory))
                throw new InvalidDataException("В ZIP есть дубликат, ссылка или специальный файл.");
            var segments = path.Split('/');
            if (Preserved.Contains(segments[0], StringComparer.OrdinalIgnoreCase))
                throw new InvalidDataException("ZIP пытается заменить пользовательские данные.");
            for (var i = 1; i <= segments.Length; i++)
            {
                var prefix = string.Join("/", segments.Take(i));
                var isFile = i == segments.Length && !isDirectory;
                if (tree.TryGetValue(prefix, out var existing) &&
                    (existing.Path != prefix || existing.IsFile || isFile))
                    throw new InvalidDataException("Конфликт имён файлов и каталогов ZIP.");
                tree[prefix] = (prefix, isFile);
            }
            if (isDirectory)
            {
                if (entry.Length != 0) throw new InvalidDataException("Каталог ZIP содержит данные.");
                continue;
            }
            if (entry.Length < 0 || entry.Length > MaxFile || (total += entry.Length) > MaxExpanded)
                throw new InvalidDataException("Превышен лимит распакованного ZIP.");
            files.Add(path, entry);
        }
        if (Required.Any(name => !files.ContainsKey(name)))
            throw new InvalidDataException("В ZIP отсутствует обязательный файл приложения, SBOM или release marker.");

        var markerEntry = files["winstate.release.json"];
        if (markerEntry.Length > 16 * 1024) throw new InvalidDataException("Release marker превышает лимит.");
        var markerBytes = new byte[(int)markerEntry.Length];
        await using (var markerStream = markerEntry.Open())
        {
            await markerStream.ReadExactlyAsync(markerBytes, token);
            if (markerStream.ReadByte() != -1) throw new InvalidDataException("Размер marker не совпадает.");
        }
        var marker = JsonSerializer.Deserialize<ReleasePackageMarker>(markerBytes, JsonOptions);
        if (marker is null || marker.SchemaVersion != 2 || marker.Product != "WinState" ||
            marker.Version != version || marker.Runtime != runtime || marker.Repository != ReleaseProvenance.Repository ||
            !ReleaseProvenance.IsCommit(marker.SourceCommit) ||
            !marker.SourceCommit.Equals(sourceCommit, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Release marker не соответствует версии, платформе, репозиторию или commit.");
        // No destination is created until the ZIP structure and marker have passed.
        Directory.CreateDirectory(destination);
        var result = new List<PayloadFile>();
        try
        {
            foreach (var pair in files)
            {
                var path = Path.Combine(destination, pair.Key);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                SafePaths.RequireNew(path);
                await using var input = pair.Value.Open();
                await using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                var buffer = new byte[81920];
                long written = 0;
                int count;
                while ((count = await input.ReadAsync(buffer, token)) != 0)
                {
                    if ((written += count) > pair.Value.Length)
                        throw new InvalidDataException("Фактический размер ZIP-записи превышает заявленный.");
                    digest.AppendData(buffer, 0, count);
                    await output.WriteAsync(buffer.AsMemory(0, count), token);
                }
                if (written != pair.Value.Length) throw new InvalidDataException("Фактический размер ZIP-записи не совпадает.");
                output.Flush(flushToDisk: true);
                result.Add(new(pair.Key, written, Convert.ToHexString(digest.GetHashAndReset()).ToLowerInvariant()));
            }
            return result.OrderBy(file => file.Path, StringComparer.Ordinal).ToArray();
        }
        catch
        {
            Directory.Delete(destination, recursive: true);
            throw;
        }
    }

    internal static async Task VerifyPayloadAsync(string directory, IReadOnlyList<PayloadFile> expected, CancellationToken token)
    {
        SafePaths.RejectLinks(directory);
        var stack = new Stack<string>();
        stack.Push(directory);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var files = expected.ToDictionary(item => item.Path, StringComparer.Ordinal);
        var directories = expected.SelectMany(file =>
        {
            var segments = file.Path.Split('/');
            return Enumerable.Range(1, segments.Length - 1).Select(count => string.Join("/", segments.Take(count)));
        }).ToHashSet(StringComparer.Ordinal);
        while (stack.TryPop(out var folder))
            foreach (var path in Directory.EnumerateFileSystemEntries(folder))
            {
                token.ThrowIfCancellationRequested();
                SafePaths.RejectLinks(path);
                var relative = Path.GetRelativePath(directory, path).Replace('\\', '/');
                if (Directory.Exists(path))
                {
                    if (!directories.Contains(relative)) throw new InvalidDataException("В staging появился посторонний каталог.");
                    stack.Push(path);
                    continue;
                }
                if (!files.TryGetValue(relative, out var entry) || !seen.Add(relative) ||
                    new FileInfo(path).Length != entry.SizeBytes ||
                    !string.Equals(await HashAsync(path, token), entry.Sha256, StringComparison.Ordinal))
                    throw new InvalidDataException("Staging payload изменился после проверки ZIP.");
            }
        if (seen.Count != files.Count) throw new InvalidDataException("В staging payload отсутствует файл.");
    }
}
