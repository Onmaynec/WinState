using System.Runtime.InteropServices;
using WinState.Domain.Providers;
using WinState.Domain.Security;
using WinState.Infrastructure.Configuration;

namespace WinState.App.Diagnostics;

public sealed record ReadinessCheck(string Code, string Status);
public sealed record ReadinessReport(int SchemaVersion, string WinStateVersion, int ProviderContractVersion,
    string Platform, string Architecture, bool Portable, IReadOnlyList<string> RegisteredProviders,
    IReadOnlyList<ReadinessCheck> Checks)
{
    public bool Passed => Checks.All(item => item.Status != "failed");
    public bool HasWarnings => Checks.Any(item => item.Status == "warning");
    public int ExitCode => !Passed ? 5 : HasWarnings ? 6 : 0;
}

/// <summary>Немутационная структурная проверка, без создания home/SQLite, чтения секретов и discovery.</summary>
public static class ReadinessAudit
{
    public static ReadinessReport Inspect(WinStateOptions options, IReadOnlyCollection<string> providers)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(providers);
        var checks = new List<ReadinessCheck>
        {
            new("runtime.net8_or_newer", Environment.Version.Major >= 8 ? "ok" : "failed"),
            new("platform.windows", OperatingSystem.IsWindows() ? "ok" : "warning"),
            new("providers.registration", providers.Count > 0 && providers.All(ProviderContract.IsValidProviderId) &&
                providers.Distinct(StringComparer.OrdinalIgnoreCase).Count() == providers.Count ? "ok" : "failed"),
            CheckPath("paths.home", options.HomeDirectory, directory: true),
            CheckPath("paths.profiles", options.ProfilesDirectory, directory: true),
            CheckPath("paths.logs", options.LogsDirectory, directory: true),
            CheckPath("paths.database", options.DatabasePath, directory: false),
            CheckPath("paths.config", options.ConfigPath, directory: false),
            CheckPath("paths.backups", Path.Combine(options.HomeDirectory, "backups"), directory: true),
            CheckPath("paths.transactions", Path.Combine(options.HomeDirectory, "backups", "transactions"), directory: true)
        };
        return new(1, WinStateApplication.Version, ProviderContract.Version,
            OperatingSystem.IsWindows() ? "windows" : OperatingSystem.IsLinux() ? "linux" : "other",
            RuntimeInformation.ProcessArchitecture.ToString(), options.PortableMode,
            providers.OrderBy(id => id, StringComparer.OrdinalIgnoreCase).ToArray(), checks);
    }

    private static ReadinessCheck CheckPath(string code, string path, bool directory)
    {
        try
        {
            SafePaths.RejectLinks(path);
            var attributes = File.GetAttributes(path);
            var isDirectory = attributes.HasFlag(FileAttributes.Directory);
            return new(code, isDirectory == directory ? "ok" : "failed");
        }
        catch (FileNotFoundException) { return new(code, "warning"); }
        catch (DirectoryNotFoundException) { return new(code, "warning"); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        { return new(code, "failed"); }
    }
}
