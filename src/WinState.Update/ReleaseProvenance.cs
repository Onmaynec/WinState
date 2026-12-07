using System.Diagnostics;
using WinState.Domain.Providers;
using WinState.Domain.Security;

namespace WinState.Update;

/// <summary>Проверяет подпись и identity через доверенный официальный GitHub CLI, без shell.</summary>
public static class ReleaseProvenance
{
    public const string Repository = "Onmaynec/WinState";
    public const string Workflow = Repository + "/.github/workflows/release.yml";
    public const string SourceRef = "refs/heads/main";
    internal static bool IsCommit(string? value) => value is { Length: 40 } && value.All(Uri.IsHexDigit);

    public static async Task VerifyAsync(string artifactPath, string sourceCommit, CancellationToken token)
    {
        if (!IsCommit(sourceCommit))
            throw new ArgumentException("Ожидается полный 40-символьный commit SHA.");
        var file = Path.GetFullPath(artifactPath);
        SafePaths.RejectLinks(file);
        if (!File.Exists(file)) throw new FileNotFoundException("Артефакт не найден.", file);
        var gh = ResolveGh();
        var startInfo = new ProcessStartInfo
        {
            FileName = gh,
            WorkingDirectory = Path.GetDirectoryName(gh)!,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        foreach (var argument in BuildArguments(file, sourceCommit))
            startInfo.ArgumentList.Add(argument);
        startInfo.Environment["GH_PROMPT_DISABLED"] = "1";
        startInfo.Environment["GH_NO_UPDATE_NOTIFIER"] = "1";
        startInfo.Environment.Remove("GH_DEBUG");

        using var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("Не удалось запустить GitHub CLI.");
        // Drain output without logging authentication headers, URLs or terminal control sequences.
        var stdout = process.StandardOutput.BaseStream.CopyToAsync(Stream.Null, token);
        var stderr = process.StandardError.BaseStream.CopyToAsync(Stream.Null, token);
        await ExternalProcess.WaitForExitAsync(process, token, TimeSpan.FromMinutes(2));
        await Task.WhenAll(stdout, stderr);
        if (process.ExitCode != 0)
            throw new InvalidDataException("Проверка GitHub attestation не пройдена. Нужен актуальный GitHub CLI, доступ к GitHub и подпись доверенного workflow.");
    }

    internal static string[] BuildArguments(string fullPath, string sourceCommit)
        => ["attestation", "verify", fullPath, "--hostname", "github.com", "--repo", Repository,
            "--signer-workflow", Workflow, "--source-ref", SourceRef, "--source-digest", sourceCommit.ToLowerInvariant(),
            "--deny-self-hosted-runners", "--predicate-type", "https://slsa.dev/provenance/v1"];

    private static string ResolveGh()
    {
        var explicitPath = Environment.GetEnvironmentVariable("WINSTATE_GH_PATH");
        if (!string.IsNullOrWhiteSpace(explicitPath))
        {
            if (!Path.IsPathFullyQualified(explicitPath))
                throw new InvalidDataException("WINSTATE_GH_PATH должен быть абсолютным путём к доверенному gh.");
            var full = Path.GetFullPath(explicitPath);
            SafePaths.RejectLinks(full);
            if (!File.Exists(full)) throw new FileNotFoundException("GitHub CLI не найден.");
            return full;
        }

        var name = OperatingSystem.IsWindows() ? "gh.exe" : "gh";
        var candidates = OperatingSystem.IsWindows()
            ? new[] { Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "GitHub CLI") }
            : new[] { "/usr/bin", "/usr/local/bin" };
        foreach (var directory in candidates.Concat((Environment.GetEnvironmentVariable("PATH") ?? "")
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)))
        {
            if (!Path.IsPathFullyQualified(directory)) continue;
            var full = Path.GetFullPath(Path.Combine(directory, name));
            if (string.Equals(Path.GetDirectoryName(full), Environment.CurrentDirectory,
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)) continue;
            if (!File.Exists(full)) continue;
            SafePaths.RejectLinks(full);
            return full;
        }
        throw new InvalidDataException("Не найден доверенный GitHub CLI (gh). Установите его отдельно или задайте WINSTATE_GH_PATH; установка обновления остановлена.");
    }
}
