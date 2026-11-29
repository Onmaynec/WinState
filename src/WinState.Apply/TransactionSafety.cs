using System.Security.Cryptography;
using System.Text.Json;

namespace WinState.Apply;

/// <summary>Один writer на backup root. Файл блокировки не удаляется: ОС освобождает handle даже при аварии.</summary>
public static class TransactionSafety
{
    public static IDisposable Acquire(string backupRoot)
    {
        Directory.CreateDirectory(backupRoot);
        try
        {
            return new FileStream(Path.Combine(backupRoot, ".transaction.lock"),
                FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException exception)
        {
            throw new InvalidOperationException("Другой процесс WinState выполняет транзакцию в этом home.", exception);
        }
    }

    public static string RootForManifest(string manifestPath)
    {
        var directory = new FileInfo(Path.GetFullPath(manifestPath)).Directory;
        var transactions = directory?.Parent;
        if (transactions?.Parent is not { } root
            || transactions.Name != "transactions"
            || Path.GetFileName(manifestPath) != "transaction.json")
            throw new InvalidDataException("Ожидается журнал backups/transactions/<id>/transaction.json.");
        return root.FullName;
    }

    public static async Task WriteDurableAsync(string path, byte[] bytes, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var temporary = path + $".{Guid.NewGuid():N}.tmp";
        try
        {
            await using (var stream = new FileStream(temporary, FileMode.CreateNew,
                FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            {
                await stream.WriteAsync(bytes, cancellationToken);
                await stream.FlushAsync(cancellationToken);
                stream.Flush(flushToDisk: true);
            }
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary))
                File.Delete(temporary);
        }
    }

    public static async Task<string> HashAsync(string path, CancellationToken cancellationToken)
    {
        await using var stream = File.OpenRead(path);
        return Convert.ToHexString(await SHA256.HashDataAsync(stream, cancellationToken));
    }

    // Conservative LIFO across all engines in the same home, including legacy checkpoints.
    // Unknown/corrupt journals fail closed instead of allowing a potentially destructive rollback.
    public static async Task EnsureAllowedAsync(
        string backupRoot, string? currentPath, DateTimeOffset? startedAt, CancellationToken cancellationToken)
    {
        foreach (var (folder, filename) in new[] {
            ("transactions", "transaction.json"), ("workspace", "transaction.json"),
            ("environment", "manifest.json") })
        {
            var root = Path.Combine(backupRoot, folder);
            if (!Directory.Exists(root))
                continue;
            foreach (var path in Directory.EnumerateDirectories(root).Select(directory => Path.Combine(directory, filename))
                .Where(File.Exists))
            {
                if (currentPath is not null && Path.GetFullPath(path).Equals(
                    Path.GetFullPath(currentPath), OperatingSystem.IsWindows() ?
                    StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
                    continue;
                cancellationToken.ThrowIfCancellationRequested();
                using var json = JsonDocument.Parse(await File.ReadAllTextAsync(path, cancellationToken));
                if (json.RootElement.ValueKind != JsonValueKind.Object)
                    throw new InvalidDataException($"Повреждённый журнал: {path}");
                var properties = json.RootElement.EnumerateObject().ToDictionary(
                    item => item.Name, item => item.Value, StringComparer.OrdinalIgnoreCase);
                if (!properties.TryGetValue("status", out var status)
                    || !(properties.TryGetValue("startedAt", out var date) || properties.TryGetValue("createdAt", out date))
                    || date.ValueKind != JsonValueKind.String || !date.TryGetDateTimeOffset(out var at)
                    || !properties.TryGetValue("schemaVersion", out var version)
                    || version.ValueKind != JsonValueKind.Number || !version.TryGetInt32(out var schema))
                    throw new InvalidDataException($"Повреждённый журнал: {path}");
                if (schema != 1 && !(folder == "transactions" && schema == 2))
                    throw new InvalidDataException($"Неизвестная схема журнала: {path}");
                var statusText = status.ValueKind == JsonValueKind.String ? status.GetString() : null;
                var statusNumber = status.ValueKind == JsonValueKind.Number ? status.GetInt32() : -1;
                var safe = statusText is "rolled-back" or "failed-rolled-back";
                var successful = statusText == "succeeded";
                if (folder == "transactions")
                {
                    if (!Enum.IsDefined(typeof(WinState.Domain.Transactions.TransactionStatus), statusNumber))
                        throw new InvalidDataException($"Неизвестный статус: {path}");
                    safe = statusNumber == (int)WinState.Domain.Transactions.TransactionStatus.RolledBack;
                    successful = statusNumber == (int)WinState.Domain.Transactions.TransactionStatus.Succeeded
                        || statusNumber == (int)WinState.Domain.Transactions.TransactionStatus.SucceededRebootPending
                        || statusNumber == (int)WinState.Domain.Transactions.TransactionStatus.ManuallyAcknowledged;
                }
                if (safe)
                    continue;
                if (startedAt is null ? !successful : at >= startedAt.Value)
                    throw new InvalidOperationException(
                        $"Сначала завершите или восстановите транзакцию {Path.GetFileName(Path.GetDirectoryName(path))}: {path}");
            }
        }
    }
}
