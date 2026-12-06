using System.Security.Cryptography;
using System.Text.Json;

namespace WinState.App;

/// <summary>Файлы наблюдения никогда не перезаписывают существующие данные; временные пути уникальны.</summary>
internal static class SnapshotFiles
{
    internal static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    internal const int MaxBytes = 32 * 1024 * 1024;
    internal static string Sha256(ReadOnlySpan<byte> bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    internal static void RequireNew(string path)
    {
        RejectLinks(path);
        if (File.Exists(path) || Directory.Exists(path))
            throw new IOException("Файл наблюдения уже существует. Выберите новый путь.");
    }

    internal static void RejectLinks(string path)
    {
        for (string? item = Path.GetFullPath(path); item is not null; item = Path.GetDirectoryName(item))
        {
            try
            {
                if ((File.GetAttributes(item) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("Ссылки и junctions в путях снимков запрещены.");
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
        }
    }

    internal static async Task WriteNewAsync(string path, byte[] bytes, CancellationToken token)
    {
        if (bytes.Length > MaxBytes) throw new InvalidDataException("Снимок превышает лимит 32 МиБ.");
        path = Path.GetFullPath(path);
        RequireNew(path);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        RejectLinks(path);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        var ownsTemporary = false;
        try
        {
            await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                4096, FileOptions.WriteThrough))
            {
                ownsTemporary = true;
                await stream.WriteAsync(bytes, token);
                stream.Flush(flushToDisk: true);
            }
            token.ThrowIfCancellationRequested();
            RequireNew(path);
            File.Move(temporary, path, overwrite: false);
            ownsTemporary = false;
        }
        finally { if (ownsTemporary) File.Delete(temporary); }
    }

    internal static async Task<byte[]> ReadAsync(string path, CancellationToken token)
    {
        RejectLinks(path);
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length > MaxBytes) throw new InvalidDataException("Снимок превышает лимит 32 МиБ.");
        var bytes = new byte[(int)stream.Length];
        await stream.ReadExactlyAsync(bytes, token);
        if (stream.ReadByte() != -1) throw new IOException("Файл изменился при чтении.");
        return bytes;
    }
}

public sealed record CaptureVerification(string ProfilePath, string ExpectedSha256, string ActualSha256, bool Matches);

public static class CaptureIntegrity
{
    public static async Task<CaptureVerification> VerifyAsync(string path, CancellationToken token)
    {
        var fullPath = Path.GetFullPath(path);
        using var manifest = JsonDocument.Parse(await SnapshotFiles.ReadAsync(fullPath + ".snapshot.json", token));
        var root = manifest.RootElement;
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("schemaVersion", out var schema) ||
            schema.ValueKind != JsonValueKind.Number || !schema.TryGetInt32(out var version) || version is not (1 or 2) ||
            !root.TryGetProperty("product", out var product) || product.ValueKind != JsonValueKind.String || product.GetString() != "WinState" ||
            !root.TryGetProperty("sha256", out var digest) || digest.ValueKind != JsonValueKind.String ||
            digest.GetString() is not { Length: 64 } expected || !expected.All(Uri.IsHexDigit))
            throw new InvalidDataException("Некорректный манифест Capture.");
        var actual = SnapshotFiles.Sha256(await SnapshotFiles.ReadAsync(fullPath, token));
        return new(fullPath, expected.ToLowerInvariant(), actual, string.Equals(expected, actual, StringComparison.OrdinalIgnoreCase));
    }
}
