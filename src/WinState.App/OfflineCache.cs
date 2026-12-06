using System.Security.Cryptography;

namespace WinState.App;

public sealed record CachedArtifact(string Sha256, long SizeBytes);

/// <summary>Offline, content-addressed store. Never downloads or executes artifacts.</summary>
public sealed class OfflineCache(string home)
{
    private const long MaxBytes = 1024L * 1024 * 1024;
    private readonly string _directory = Path.Combine(Path.GetFullPath(home), "cache", "sha256");

    public async Task<CachedArtifact> AddAsync(string source, string expectedSha256, CancellationToken token)
    {
        var hash = Normalize(expectedSha256);
        var target = PathFor(hash);
        // Even when deduplicating, verify the supplied bytes against the expected digest.
        if (File.Exists(target))
        {
            var incoming = await ReadAsync(source, hash, null, token);
            var existing = await VerifyAsync(hash, token);
            if (incoming.SizeBytes != existing.SizeBytes) throw new InvalidDataException("Размер кеша не совпадает.");
            return existing;
        }
        return await CopyNewAsync(source, target, hash, token);
    }

    public Task<CachedArtifact> VerifyAsync(string sha256, CancellationToken token)
    {
        var hash = Normalize(sha256);
        return ReadAsync(PathFor(hash), hash, null, token);
    }

    public Task<CachedArtifact> ExportAsync(string sha256, string destination, CancellationToken token)
    {
        var hash = Normalize(sha256);
        return CopyNewAsync(PathFor(hash), Path.GetFullPath(destination), hash, token);
    }

    public IReadOnlyList<CachedArtifact> List()
    {
        SnapshotFiles.RejectLinks(_directory);
        if (!Directory.Exists(_directory)) return [];
        return Directory.EnumerateFiles(_directory).Select(path =>
        {
            var name = Path.GetFileName(path);
            if (!PortableBundle.IsDigest(name) || name != name.ToLowerInvariant()) return null;
            SnapshotFiles.RejectLinks(path);
            return new CachedArtifact(name, new FileInfo(path).Length);
        }).OfType<CachedArtifact>().OrderBy(item => item.Sha256, StringComparer.Ordinal).ToArray();
    }

    private string PathFor(string hash) => Path.Combine(_directory, hash);
    private static string Normalize(string sha256) => PortableBundle.IsDigest(sha256)
        ? sha256.ToLowerInvariant() : throw new ArgumentException("Ожидается 64-символьный SHA-256.");

    private static async Task<CachedArtifact> CopyNewAsync(string source, string destination, string hash, CancellationToken token)
    {
        SnapshotFiles.RequireNew(destination);
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        SnapshotFiles.RejectLinks(destination);
        var temporary = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        var owned = false;
        try
        {
            CachedArtifact result;
            await using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                owned = true;
                result = await ReadAsync(source, hash, output, token);
                output.Flush(flushToDisk: true);
            }
            token.ThrowIfCancellationRequested();
            SnapshotFiles.RequireNew(destination);
            File.Move(temporary, destination, overwrite: false);
            owned = false;
            return result;
        }
        finally { if (owned) File.Delete(temporary); }
    }

    private static async Task<CachedArtifact> ReadAsync(string path, string hash, Stream? output, CancellationToken token)
    {
        SnapshotFiles.RejectLinks(path);
        await using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (input.Length > MaxBytes) throw new InvalidDataException("Артефакт превышает лимит 1 ГиБ.");
        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[128 * 1024];
        long size = 0;
        int count;
        while ((count = await input.ReadAsync(buffer, token)) != 0)
        {
            size += count;
            if (size > MaxBytes) throw new InvalidDataException("Артефакт превышает лимит 1 ГиБ.");
            digest.AppendData(buffer, 0, count);
            if (output is not null) await output.WriteAsync(buffer.AsMemory(0, count), token);
        }
        if (!Convert.ToHexString(digest.GetHashAndReset()).Equals(hash, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("SHA-256 артефакта не совпадает.");
        return new(hash, size);
    }
}
