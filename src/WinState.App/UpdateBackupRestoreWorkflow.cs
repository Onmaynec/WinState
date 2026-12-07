using System.Diagnostics;
using System.Text;
using System.Text.Json;
using WinState.Domain.Security;

namespace WinState.App;

/// <summary>Подготавливает безопасное восстановление установки из updater backup.</summary>
public sealed class UpdateBackupRestoreWorkflow
{
    private static readonly string[] PreservedDirectories = { ".winstate", "profiles", "logs", "updates", "backups", "cache" };
    private readonly string _homeDirectory;

    public UpdateBackupRestoreWorkflow(string homeDirectory)
    {
        _homeDirectory = Path.GetFullPath(homeDirectory ?? throw new ArgumentNullException(nameof(homeDirectory)));
    }

    public async Task<UpdateRestorePreparationReport> PrepareAsync(
        string backupDirectory,
        string? installDirectory,
        bool launch,
        CancellationToken cancellationToken)
    {
        var backup = Path.GetFullPath(backupDirectory);
        var install = Path.GetFullPath(string.IsNullOrWhiteSpace(installDirectory)
            ? AppContext.BaseDirectory
            : installDirectory);
        SafePaths.RejectLinks(backup);
        SafePaths.RejectLinks(install);
        if (string.Equals(backup, install, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal) ||
            IsInside(backup, install) || IsInside(install, backup))
            throw new InvalidDataException("Updater backup и каталог установки должны быть отдельными деревьями.");
        if (!Directory.Exists(backup))
        {
            throw new DirectoryNotFoundException($"Updater backup не найден: {backup}");
        }

        _ = EnumerateSafeFiles(backup, null).ToArray();
        var backupExecutable = Path.Combine(backup, "winstate.exe");
        var backupMarker = Path.Combine(backup, "winstate.release.json");
        if (!File.Exists(backupExecutable) || !File.Exists(backupMarker))
        {
            throw new InvalidDataException(
                "Updater backup должен содержать winstate.exe и winstate.release.json.");
        }

        try
        {
            _ = JsonDocument.Parse(await File.ReadAllTextAsync(backupMarker, cancellationToken));
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException("winstate.release.json в backup повреждён.", exception);
        }

        var operationId = $"restore-{DateTimeOffset.UtcNow:yyyyMMddHHmmss}-{Guid.NewGuid():N}";
        var operationDirectory = Path.Combine(_homeDirectory, "updates", operationId);
        var safetyBackup = Path.Combine(operationDirectory, "current-installation");
        SafePaths.RequireNew(operationDirectory);
        Directory.CreateDirectory(operationDirectory);
        await CopyDirectoryAsync(install, safetyBackup, cancellationToken);

        var scriptPath = Path.Combine(operationDirectory, "restore-update.ps1");
        await File.WriteAllTextAsync(
            scriptPath,
            BuildRestoreScript(),
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
            cancellationToken);

        var scheduled = false;
        if (launch)
        {
            if (!OperatingSystem.IsWindows())
            {
                throw new PlatformNotSupportedException(
                    "Автоматический запуск restore script поддерживается только в Windows.");
            }

            var startInfo = new ProcessStartInfo
            {
                FileName = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),
                    "WindowsPowerShell", "v1.0", "powershell.exe"),
                UseShellExecute = false,
                CreateNoWindow = true
            };
            foreach (var argument in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", scriptPath,
                "-Backup", backup, "-Target", install, "-ParentPid", Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture) })
                startInfo.ArgumentList.Add(argument);
            using var process = Process.Start(startInfo);
            scheduled = process is not null;
            if (!scheduled)
            {
                throw new InvalidOperationException("Не удалось запустить restore script.");
            }
        }

        return new UpdateRestorePreparationReport(
            backup,
            install,
            safetyBackup,
            scriptPath,
            scheduled,
            scheduled
                ? "Восстановление запланировано после завершения текущего процесса."
                : "Restore script подготовлен без запуска.");
    }

    private static async Task CopyDirectoryAsync(
        string source,
        string destination,
        CancellationToken cancellationToken)
    {
        if (!Directory.Exists(source))
        {
            return;
        }

        var sourcePath = Path.GetFullPath(source);
        var destinationPath = Path.GetFullPath(destination);
        var files = EnumerateSafeFiles(sourcePath, destinationPath).ToArray();

        Directory.CreateDirectory(destinationPath);
        foreach (var file in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var relative = Path.GetRelativePath(sourcePath, file);
            if (IsPreserved(relative))
            {
                continue;
            }

            var target = Path.Combine(destinationPath, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            await using var input = File.OpenRead(file);
            SafePaths.RequireNew(target);
            await using var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            await input.CopyToAsync(output, cancellationToken);
        }
    }

    private static IEnumerable<string> EnumerateSafeFiles(string root, string? excluded)
    {
        SafePaths.RejectLinks(root);
        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.TryPop(out var folder))
            foreach (var path in Directory.EnumerateFileSystemEntries(folder))
            {
                if (excluded is not null && (string.Equals(path, excluded, OperatingSystem.IsWindows() ?
                    StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal) || IsInside(path, excluded)))
                    continue;
                if (IsPreserved(Path.GetRelativePath(root, path))) continue;
                SafePaths.RejectLinks(path);
                if (Directory.Exists(path)) pending.Push(path);
                else yield return path;
            }
    }

    private static bool IsInside(string candidate, string directory)
    {
        var candidatePath = Path.GetFullPath(candidate);
        var directoryPath = Path.GetFullPath(directory)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            + Path.DirectorySeparatorChar;
        return candidatePath.StartsWith(
            directoryPath,
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
    }

    private static bool IsPreserved(string relative)
    {
        var first = relative.Split(
            new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar },
            StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        return first is not null
            && PreservedDirectories.Contains(first, StringComparer.OrdinalIgnoreCase);
    }

    private static string BuildRestoreScript()
        => """
        param(
          [Parameter(Mandatory=$true)][string]$Backup,
          [Parameter(Mandatory=$true)][string]$Target,
          [Parameter(Mandatory=$true)][int]$ParentPid
        )
        $ErrorActionPreference = 'Stop'
        try {
          Wait-Process -Id $ParentPid -ErrorAction SilentlyContinue
          $preserve = @('.winstate', 'profiles', 'logs', 'updates', 'backups', 'cache')
          function Assert-Tree([string]$Path, [bool]$SkipPreserved) {
            $item = Get-Item -LiteralPath $Path -Force
            if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Reparse point.' }
            if ($item.PSIsContainer) {
              Get-ChildItem -LiteralPath $Path -Force | ForEach-Object {
                if (-not $SkipPreserved -or $_.Name -notin $preserve) { Assert-Tree $_.FullName $false }
              }
            }
          }
          Assert-Tree $Backup $true
          Assert-Tree $Target $true
          Get-ChildItem -LiteralPath $Backup -Force | ForEach-Object {
            if ($preserve -contains $_.Name) { return }
            $destination = Join-Path $Target $_.Name
            if ($_.PSIsContainer) {
              Copy-Item -LiteralPath $_.FullName -Destination $destination -Recurse -Force
            } else {
              Copy-Item -LiteralPath $_.FullName -Destination $destination -Force
            }
          }
          Set-Content -LiteralPath (Join-Path $Target 'restore-success.txt') -Value ([DateTimeOffset]::UtcNow.ToString('O')) -Encoding UTF8
          Start-Process -FilePath (Join-Path $Target 'winstate.exe')
        } catch {
          Set-Content -LiteralPath (Join-Path (Split-Path -Parent $PSCommandPath) 'restore-error.log') -Value ($_ | Out-String) -Encoding UTF8
          exit 1
        }
        """;
}
