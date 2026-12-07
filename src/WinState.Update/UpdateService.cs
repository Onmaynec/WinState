using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using WinState.Domain.Security;

namespace WinState.Update;

public enum UpdateChannel
{
    Stable,
    Prerelease
}

public enum AutomaticUpdateMode
{
    Off,
    Check,
    Prompt,
    Install
}

public sealed record UpdateSettings
{
    public string Repository { get; init; } = "Onmaynec/WinState";
    public UpdateChannel Channel { get; init; } = UpdateChannel.Prerelease;
    public AutomaticUpdateMode Mode { get; init; } = AutomaticUpdateMode.Prompt;
    public TimeSpan CheckInterval { get; init; } = TimeSpan.FromHours(6);
    public TimeSpan NetworkTimeout { get; init; } = TimeSpan.FromSeconds(6);
    public string RuntimeIdentifier { get; init; } = RuntimeInformation.ProcessArchitecture == Architecture.Arm64
        ? "win-arm64"
        : "win-x64";

    public static UpdateSettings FromEnvironment()
    {
        var repository = Environment.GetEnvironmentVariable("WINSTATE_UPDATE_REPOSITORY");
        var channel = ParseChannel(Environment.GetEnvironmentVariable("WINSTATE_UPDATE_CHANNEL"));
        var mode = ParseMode(Environment.GetEnvironmentVariable("WINSTATE_AUTO_UPDATE"));
        var interval = ParsePositiveInt(
            Environment.GetEnvironmentVariable("WINSTATE_UPDATE_INTERVAL_HOURS"),
            6);
        var timeout = ParsePositiveInt(
            Environment.GetEnvironmentVariable("WINSTATE_UPDATE_TIMEOUT_SECONDS"),
            6);
        var runtime = Environment.GetEnvironmentVariable("WINSTATE_UPDATE_RUNTIME");

        return new UpdateSettings
        {
            Repository = string.IsNullOrWhiteSpace(repository)
                ? "Onmaynec/WinState"
                : repository.Trim(),
            Channel = channel,
            Mode = mode,
            CheckInterval = TimeSpan.FromHours(interval),
            NetworkTimeout = TimeSpan.FromSeconds(timeout),
            RuntimeIdentifier = string.IsNullOrWhiteSpace(runtime)
                ? RuntimeInformation.ProcessArchitecture == Architecture.Arm64
                    ? "win-arm64"
                    : "win-x64"
                : runtime.Trim()
        };
    }

    private static UpdateChannel ParseChannel(string? value)
        => value?.Trim().ToLowerInvariant() switch
        {
            "stable" => UpdateChannel.Stable,
            _ => UpdateChannel.Prerelease
        };

    private static AutomaticUpdateMode ParseMode(string? value)
        => value?.Trim().ToLowerInvariant() switch
        {
            "0" or "false" or "off" or "disabled" => AutomaticUpdateMode.Off,
            "check" or "notify" => AutomaticUpdateMode.Check,
            "install" or "auto" => AutomaticUpdateMode.Install,
            _ => AutomaticUpdateMode.Prompt
        };

    private static int ParsePositiveInt(string? value, int fallback)
        => int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
            && parsed > 0
                ? parsed
                : fallback;
}

public sealed record ReleaseAsset(
    string Name,
    long Size,
    Uri DownloadUrl);

public sealed record ReleaseInfo(
    string Tag,
    SemanticVersion Version,
    string Name,
    bool IsPrerelease,
    DateTimeOffset PublishedAt,
    Uri PageUrl,
    IReadOnlyList<ReleaseAsset> Assets)
{
    public string? SourceCommit { get; init; }
}

public sealed record UpdateCheckResult(
    string CurrentVersion,
    ReleaseInfo? Release,
    bool IsUpdateAvailable,
    string Message);

public sealed record UpdateDownloadResult(
    ReleaseInfo Release,
    string ArchivePath,
    string PayloadDirectory,
    string Sha256,
    long BytesDownloaded);

public sealed record UpdateInstallResult(
    bool Scheduled,
    bool RequiresExit,
    string Message,
    string? ScriptPath);

public sealed record UpdateCheckLedger
{
    public DateTimeOffset LastCheckedAtUtc { get; init; }
    public string CurrentVersion { get; init; } = string.Empty;
    public string? LatestVersion { get; init; }
    public bool UpdateAvailable { get; init; }
}

public sealed class SemanticVersion : IComparable<SemanticVersion>
{
    private SemanticVersion(
        int major,
        int minor,
        int patch,
        IReadOnlyList<string> preRelease,
        string original)
    {
        Major = major;
        Minor = minor;
        Patch = patch;
        PreRelease = preRelease;
        Original = original;
    }

    public int Major { get; }
    public int Minor { get; }
    public int Patch { get; }
    public IReadOnlyList<string> PreRelease { get; }
    public string Original { get; }
    public bool IsPrerelease => PreRelease.Count > 0;

    public static SemanticVersion Parse(string value)
        => TryParse(value, out var result)
            ? result!
            : throw new FormatException($"Некорректная semantic version: {value}.");

    public static bool TryParse(string? value, out SemanticVersion? result)
    {
        result = null;
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        var original = value.Trim();
        if (original.Length > 120 || !Regex.IsMatch(original,
            @"^v?(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)(?:-[0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*)?(?:\+[0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*)?$",
            RegexOptions.CultureInvariant))
            return false;
        var normalized = original.TrimStart('v');
        var withoutBuild = normalized.Split('+', 2)[0];
        var parts = withoutBuild.Split('-', 2);
        var core = parts[0].Split('.');
        if (core.Length < 3
            || !int.TryParse(core[0], NumberStyles.None, CultureInfo.InvariantCulture, out var major)
            || !int.TryParse(core[1], NumberStyles.None, CultureInfo.InvariantCulture, out var minor)
            || !int.TryParse(core[2], NumberStyles.None, CultureInfo.InvariantCulture, out var patch)
            || major < 0
            || minor < 0
            || patch < 0)
        {
            return false;
        }

        var preRelease = parts.Length == 2
            ? parts[1]
                .Split('.', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            : Array.Empty<string>();
        if (preRelease.Any(item => item.Length > 1 && item[0] == '0' && item.All(char.IsAsciiDigit)))
            return false;
        result = new SemanticVersion(major, minor, patch, preRelease, normalized);
        return true;
    }

    public int CompareTo(SemanticVersion? other)
    {
        if (other is null)
        {
            return 1;
        }

        var core = Major.CompareTo(other.Major);
        if (core != 0)
        {
            return core;
        }

        core = Minor.CompareTo(other.Minor);
        if (core != 0)
        {
            return core;
        }

        core = Patch.CompareTo(other.Patch);
        if (core != 0)
        {
            return core;
        }

        if (PreRelease.Count == 0 && other.PreRelease.Count == 0)
        {
            return 0;
        }

        if (PreRelease.Count == 0)
        {
            return 1;
        }

        if (other.PreRelease.Count == 0)
        {
            return -1;
        }

        var length = Math.Max(PreRelease.Count, other.PreRelease.Count);
        for (var index = 0; index < length; index++)
        {
            if (index >= PreRelease.Count)
            {
                return -1;
            }

            if (index >= other.PreRelease.Count)
            {
                return 1;
            }

            var left = PreRelease[index];
            var right = other.PreRelease[index];
            var leftNumeric = int.TryParse(left, NumberStyles.None, CultureInfo.InvariantCulture, out var leftNumber);
            var rightNumeric = int.TryParse(right, NumberStyles.None, CultureInfo.InvariantCulture, out var rightNumber);
            int comparison;
            if (leftNumeric && rightNumeric)
            {
                comparison = leftNumber.CompareTo(rightNumber);
            }
            else if (leftNumeric)
            {
                comparison = -1;
            }
            else if (rightNumeric)
            {
                comparison = 1;
            }
            else
            {
                comparison = string.Compare(left, right, StringComparison.OrdinalIgnoreCase);
            }

            if (comparison != 0)
            {
                return comparison;
            }
        }

        return 0;
    }

    public override string ToString() => Original;
}

public sealed class UpdateService : IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = true
    };

    private readonly UpdateSettings _settings;
    private readonly HttpClient _httpClient;
    private readonly bool _ownsClient;
    private UpdateDownloadResult? _staged;
    private IReadOnlyList<PayloadFile>? _stagedFiles;

    public UpdateService(UpdateSettings? settings = null, HttpClient? httpClient = null)
    {
        _settings = settings ?? UpdateSettings.FromEnvironment();
        _ownsClient = httpClient is null;
        if (!Regex.IsMatch(_settings.Repository, @"^[A-Za-z0-9_-]+/[A-Za-z0-9_.-]+$", RegexOptions.CultureInvariant) ||
            _settings.Repository.Split('/')[1] is "." or "..")
            throw new ArgumentException("Некорректное имя репозитория обновлений.");
        if (_settings.RuntimeIdentifier is not ("win-x64" or "win-arm64"))
            throw new ArgumentException("Неподдерживаемый runtime обновления.");
        _httpClient = httpClient ?? new HttpClient(new HttpClientHandler { AllowAutoRedirect = false });
        _httpClient.Timeout = _settings.NetworkTimeout;
        if (!_httpClient.DefaultRequestHeaders.UserAgent.Any())
        {
            _httpClient.DefaultRequestHeaders.UserAgent.ParseAdd("WinState-Updater/1.7");
        }

        _httpClient.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
    }

    public UpdateSettings Settings => _settings;

    public bool CanSelfInstall
        => OperatingSystem.IsWindows()
            && File.Exists(Path.Combine(AppContext.BaseDirectory, "winstate.release.json"))
            && File.Exists(GetExecutablePath());

    public async Task<UpdateCheckResult> CheckAsync(
        string currentVersion,
        CancellationToken cancellationToken)
    {
        var current = SemanticVersion.Parse(currentVersion);
        var releases = await GetReleasesAsync(cancellationToken);
        var latest = releases
            .Where(release => _settings.Channel == UpdateChannel.Prerelease || !release.IsPrerelease)
            .OrderByDescending(release => release.Version)
            .FirstOrDefault();

        if (latest is null)
        {
            return new UpdateCheckResult(
                currentVersion,
                null,
                false,
                "Подходящие GitHub Releases не найдены.");
        }

        var available = latest.Version.CompareTo(current) > 0;
        return new UpdateCheckResult(
            currentVersion,
            latest,
            available,
            available
                ? $"Доступна WinState {latest.Version}."
                : $"WinState {currentVersion} уже актуален.");
    }

    public async Task<UpdateDownloadResult> DownloadAndStageAsync(
        ReleaseInfo release,
        IProgress<double>? progress,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(release);
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException(
                "Автоматическая установка release package поддерживается только в Windows.");
        }

        _staged = null;
        _stagedFiles = null;
        var version = release.Version.ToString();
        var (archiveAsset, checksumAsset) = SelectAssets(release, _settings);
        var commit = release.SourceCommit!;
        var root = Path.Combine(Path.GetTempPath(), "WinState", "updates", Guid.NewGuid().ToString("N"));
        SafePaths.RequireNew(root);
        Directory.CreateDirectory(root);
        var payloadDirectory = Path.Combine(root, "payload");
        try
        {
            var archivePath = Path.Combine(root, archiveAsset.Name);
            var checksumPath = Path.Combine(root, checksumAsset.Name);
            var bytes = await DownloadFileAsync(archiveAsset, archivePath, ReleasePackage.MaxArchive, progress, cancellationToken);
            _ = await DownloadFileAsync(checksumAsset, checksumPath, 4096, null, cancellationToken);
            var expectedHash = ReleasePackage.ParseChecksum(await File.ReadAllTextAsync(checksumPath, cancellationToken), archiveAsset.Name);
            var actualHash = await ReleasePackage.HashAsync(archivePath, cancellationToken);
            if (!actualHash.Equals(expectedHash, StringComparison.Ordinal))
                throw new InvalidDataException("SHA-256 ZIP не совпадает с опубликованным checksum.");

            // Hold the verified bytes open on Windows until provenance and extraction have finished.
            await using var lockedArchive = new FileStream(archivePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            await ReleaseProvenance.VerifyAsync(archivePath, commit, cancellationToken);
            var files = await ReleasePackage.ExtractAsync(archivePath, payloadDirectory, version,
                _settings.RuntimeIdentifier, commit, actualHash, cancellationToken);
            var result = new UpdateDownloadResult(release, archivePath, payloadDirectory, actualHash, bytes);
            _stagedFiles = files;
            _staged = result;
            return result;
        }
        catch
        {
            Directory.Delete(root, recursive: true);
            throw;
        }
    }

    internal static (ReleaseAsset Archive, ReleaseAsset Checksum) SelectAssets(ReleaseInfo release, UpdateSettings settings)
    {
        if (!string.Equals(settings.Repository, ReleaseProvenance.Repository, StringComparison.OrdinalIgnoreCase) ||
            settings.RuntimeIdentifier is not ("win-x64" or "win-arm64") ||
            !ReleaseProvenance.IsCommit(release.SourceCommit) || release.Tag != "v" + release.Version)
            throw new InvalidDataException("Автоматическое обновление требует официальный релиз с точным тегом и commit SHA.");
        var expectedName = $"WinState-{release.Version}-{settings.RuntimeIdentifier}.zip";
        ReleaseAsset Find(string name, long limit)
        {
            var matches = release.Assets.Where(asset => asset.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (matches.Length != 1 || matches[0].Name != name || matches[0].Size <= 0 || matches[0].Size > limit)
                throw new InvalidDataException("Отсутствует однозначный релизный asset допустимого размера: " + name);
            var asset = matches[0];
            var expectedUrl = $"https://github.com/{ReleaseProvenance.Repository}/releases/download/{release.Tag}/{name}";
            if (!asset.DownloadUrl.AbsoluteUri.Equals(expectedUrl, StringComparison.Ordinal))
                throw new InvalidDataException("URL asset не совпадает с официальным GitHub Release.");
            return asset;
        }
        return (Find(expectedName, ReleasePackage.MaxArchive), Find(expectedName + ".sha256", 4096));
    }

    public async Task<UpdateInstallResult> ScheduleInstallAsync(
        UpdateDownloadResult download,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(download);
        cancellationToken.ThrowIfCancellationRequested();
        if (!CanSelfInstall)
        {
            return new UpdateInstallResult(
                false,
                false,
                "Self-update доступен только для распакованной release-сборки. Для исходников используйте git pull.",
                null);
        }

        if (!ReferenceEquals(download, _staged) || _stagedFiles is null ||
            download.Release.Version.CompareTo(SemanticVersion.Parse(typeof(UpdateService).Assembly.GetName().Version!.ToString(3))) <= 0)
            throw new InvalidDataException("Установка разрешена только для свежего проверенного staging текущего процесса.");
        await ReleasePackage.VerifyPayloadAsync(download.PayloadDirectory, _stagedFiles, cancellationToken);
        var integrityPath = Path.Combine(Path.GetDirectoryName(download.PayloadDirectory)!, "payload-integrity.json");
        await using (var integrity = new FileStream(integrityPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            await JsonSerializer.SerializeAsync(integrity, _stagedFiles, cancellationToken: cancellationToken);
        var integrityHash = await ReleasePackage.HashAsync(integrityPath, cancellationToken);

        var destination = AppContext.BaseDirectory.TrimEnd(
            Path.DirectorySeparatorChar,
            Path.AltDirectorySeparatorChar);
        SafePaths.RejectLinks(destination);
        var executable = GetExecutablePath();
        var scriptPath = Path.Combine(Path.GetDirectoryName(download.PayloadDirectory)!, $"apply-{Guid.NewGuid():N}.ps1");
        await using (var script = new FileStream(scriptPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            await script.WriteAsync(System.Text.Encoding.UTF8.GetBytes(UpdaterScript), cancellationToken);

        var startInfo = new ProcessStartInfo
        {
            FileName = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell", "v1.0", "powershell.exe"),
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden
        };
        startInfo.ArgumentList.Add("-NoProfile");
        startInfo.ArgumentList.Add("-NonInteractive");
        startInfo.ArgumentList.Add("-ExecutionPolicy");
        startInfo.ArgumentList.Add("Bypass");
        startInfo.ArgumentList.Add("-File");
        startInfo.ArgumentList.Add(scriptPath);
        startInfo.ArgumentList.Add("-ProcessId");
        startInfo.ArgumentList.Add(Environment.ProcessId.ToString(CultureInfo.InvariantCulture));
        startInfo.ArgumentList.Add("-Source");
        startInfo.ArgumentList.Add(download.PayloadDirectory);
        startInfo.ArgumentList.Add("-Destination");
        startInfo.ArgumentList.Add(destination);
        startInfo.ArgumentList.Add("-Executable");
        startInfo.ArgumentList.Add(executable);
        startInfo.ArgumentList.Add("-Version");
        startInfo.ArgumentList.Add(download.Release.Version.ToString());

        startInfo.ArgumentList.Add("-Integrity");
        startInfo.ArgumentList.Add(integrityPath);
        startInfo.ArgumentList.Add("-IntegrityHash");
        startInfo.ArgumentList.Add(integrityHash);
        var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("Не удалось запустить updater process.");
        process.Dispose();
        _staged = null;
        _stagedFiles = null;
        return new UpdateInstallResult(
            true,
            true,
            $"WinState {download.Release.Version} будет установлена после завершения текущего процесса.",
            scriptPath);
    }

    public async Task<bool> ShouldCheckAsync(
        string stateDirectory,
        string currentVersion,
        CancellationToken cancellationToken)
    {
        if (_settings.Mode == AutomaticUpdateMode.Off)
        {
            return false;
        }

        var path = GetLedgerPath(stateDirectory);
        SafePaths.RejectLinks(path);
        if (!File.Exists(path))
        {
            return true;
        }

        try
        {
            var json = await File.ReadAllTextAsync(path, cancellationToken);
            var ledger = JsonSerializer.Deserialize<UpdateCheckLedger>(json, JsonOptions);
            return ledger is null
                || !ledger.CurrentVersion.Equals(currentVersion, StringComparison.OrdinalIgnoreCase)
                || DateTimeOffset.UtcNow - ledger.LastCheckedAtUtc >= _settings.CheckInterval;
        }
        catch (Exception exception) when (exception is IOException or JsonException or UnauthorizedAccessException)
        {
            _ = exception;
            return true;
        }
    }

    public async Task SaveLedgerAsync(
        string stateDirectory,
        UpdateCheckResult result,
        CancellationToken cancellationToken)
    {
        var path = GetLedgerPath(stateDirectory);
        SafePaths.RejectLinks(path);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var ledger = new UpdateCheckLedger
        {
            LastCheckedAtUtc = DateTimeOffset.UtcNow,
            CurrentVersion = result.CurrentVersion,
            LatestVersion = result.Release?.Version.ToString(),
            UpdateAvailable = result.IsUpdateAvailable
        };
        await File.WriteAllTextAsync(
            path,
            JsonSerializer.Serialize(ledger, JsonOptions),
            cancellationToken);
    }

    public void Dispose()
    {
        if (_ownsClient)
        {
            _httpClient.Dispose();
        }
    }

    private async Task<IReadOnlyList<ReleaseInfo>> GetReleasesAsync(
        CancellationToken cancellationToken)
    {
        var uri = new Uri($"https://api.github.com/repos/{_settings.Repository}/releases?per_page=30");
        using var response = await _httpClient.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(_settings.NetworkTimeout);
        await using var stream = await response.Content.ReadAsStreamAsync(deadline.Token);
        using var bounded = new MemoryStream();
        var buffer = new byte[81920];
        int read;
        while ((read = await stream.ReadAsync(buffer, deadline.Token)) != 0)
        {
            if (bounded.Length + read > 4 * 1024 * 1024)
                throw new InvalidDataException("Список GitHub Releases превышает лимит 4 МиБ.");
            bounded.Write(buffer, 0, read);
        }
        bounded.Position = 0;
        using var document = await JsonDocument.ParseAsync(bounded, cancellationToken: deadline.Token);
        var releases = new List<ReleaseInfo>();
        foreach (var element in document.RootElement.EnumerateArray())
        {
            if (element.TryGetProperty("draft", out var draft) && draft.GetBoolean())
            {
                continue;
            }

            var tag = element.GetProperty("tag_name").GetString() ?? string.Empty;
            if (!SemanticVersion.TryParse(tag, out var version) || version is null)
            {
                continue;
            }

            var assets = new List<ReleaseAsset>();
            if (element.TryGetProperty("assets", out var assetsElement))
            {
                foreach (var asset in assetsElement.EnumerateArray())
                {
                    var name = asset.GetProperty("name").GetString() ?? string.Empty;
                    var url = asset.GetProperty("browser_download_url").GetString();
                    if (Uri.TryCreate(url, UriKind.Absolute, out var downloadUrl))
                    {
                        assets.Add(new ReleaseAsset(
                            name,
                            asset.TryGetProperty("size", out var size) ? size.GetInt64() : 0,
                            downloadUrl));
                    }
                }
            }

            var page = element.GetProperty("html_url").GetString();
            if (!Uri.TryCreate(page, UriKind.Absolute, out var pageUrl))
            {
                continue;
            }

            var published = element.TryGetProperty("published_at", out var publishedElement)
                && DateTimeOffset.TryParse(
                    publishedElement.GetString(),
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal,
                    out var publishedAt)
                    ? publishedAt
                    : DateTimeOffset.MinValue;
            releases.Add(new ReleaseInfo(
                tag,
                version,
                element.TryGetProperty("name", out var nameElement)
                    ? nameElement.GetString() ?? tag
                    : tag,
                element.TryGetProperty("prerelease", out var prerelease)
                    && prerelease.GetBoolean(),
                published,
                pageUrl,
                assets)
            {
                SourceCommit = element.TryGetProperty("target_commitish", out var commit) ? commit.GetString() : null
            });
        }

        return releases;
    }

    private async Task<long> DownloadFileAsync(ReleaseAsset asset, string destination, long limit,
        IProgress<double>? progress, CancellationToken cancellationToken)
    {
        var url = asset.DownloadUrl;
        HttpResponseMessage? response = null;
        try
        {
            for (var redirects = 0; redirects <= 5; redirects++)
            {
                response = await _httpClient.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
                if ((int)response.StatusCode is not (301 or 302 or 303 or 307 or 308)) break;
                var location = response.Headers.Location;
                response.Dispose();
                response = null;
                if (location is null) throw new InvalidDataException("GitHub redirect без Location.");
                url = location.IsAbsoluteUri ? location : new Uri(url, location);
                if (!IsAllowedDownloadUri(url)) throw new InvalidDataException("Недоверенный адрес перенаправления GitHub.");
            }
            if (response is null) throw new InvalidDataException("Слишком много перенаправлений.");
            response.EnsureSuccessStatusCode();
            if (response.RequestMessage?.RequestUri is { } final && !IsAllowedDownloadUri(final))
                throw new InvalidDataException("Недоверенный адрес скачивания.");
            if (response.Content.Headers.ContentLength is { } length && length != asset.Size)
                throw new InvalidDataException("Размер HTTP-ответа не соответствует GitHub Release.");
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromMinutes(5));
            SafePaths.RequireNew(destination);
            await using var source = await response.Content.ReadAsStreamAsync(timeout.Token);
            await using var target = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            var buffer = new byte[81920];
            long written = 0;
            int read;
            while ((read = await source.ReadAsync(buffer, timeout.Token)) != 0)
            {
                written += read;
                if (written > asset.Size || written > limit)
                    throw new InvalidDataException("Превышен ожидаемый размер скачивания.");
                await target.WriteAsync(buffer.AsMemory(0, read), timeout.Token);
                progress?.Report(Math.Clamp((double)written / asset.Size, 0, 1));
            }
            if (written != asset.Size) throw new InvalidDataException("Скачанный файл имеет неправильный размер.");
            target.Flush(flushToDisk: true);
            return written;
        }
        finally { response?.Dispose(); }
    }

    internal static bool IsAllowedDownloadUri(Uri uri)
        => uri.IsAbsoluteUri && uri.Scheme == "https" && uri.IsDefaultPort && string.IsNullOrEmpty(uri.UserInfo) &&
            (uri.Host is "github.com" or "release-assets.githubusercontent.com" or
                "objects.githubusercontent.com" or "github-releases.githubusercontent.com");

    private static string GetLedgerPath(string stateDirectory)
        => Path.Combine(stateDirectory, "updates", "check-state.json");

    private static string GetExecutablePath()
        => Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "winstate.exe" : "winstate");

    private const string UpdaterScript = """
        param(
            [Parameter(Mandatory = $true)][int]$ProcessId,
            [Parameter(Mandatory = $true)][string]$Source,
            [Parameter(Mandatory = $true)][string]$Destination,
            [Parameter(Mandatory = $true)][string]$Executable,
            [Parameter(Mandatory = $true)][string]$Version,
            [Parameter(Mandatory = $true)][string]$Integrity,
            [Parameter(Mandatory = $true)][string]$IntegrityHash
        )

        $ErrorActionPreference = 'Stop'
        try {
            $parent = Get-Process -Id $ProcessId -ErrorAction SilentlyContinue
            if ($parent) { Wait-Process -InputObject $parent -Timeout 90 -ErrorAction Stop }
            $preserve = @('.winstate', 'profiles', 'logs', 'updates', 'backups', 'cache')
            function Assert-Tree([string]$Path, [bool]$SkipPreserved) {
                $item = Get-Item -LiteralPath $Path -Force
                if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Reparse point: $Path" }
                if ($item.PSIsContainer) {
                    Get-ChildItem -LiteralPath $Path -Force | ForEach-Object {
                        if (-not $SkipPreserved -or $_.Name -notin $preserve) { Assert-Tree $_.FullName $false }
                    }
                }
            }
            Assert-Tree $Source $false
            Assert-Tree $Destination $true
            if ((Get-FileHash -LiteralPath $Integrity -Algorithm SHA256).Hash -ne $IntegrityHash) { throw 'Integrity manifest mismatch.' }
            $expected = @(Get-Content -LiteralPath $Integrity -Raw | ConvertFrom-Json)
            $actual = @(Get-ChildItem -LiteralPath $Source -File -Recurse -Force)
            if ($expected.Count -ne $actual.Count) { throw 'Payload file count mismatch.' }
            foreach ($entry in $expected) {
                $path = Join-Path $Source $entry.Path
                $item = Get-Item -LiteralPath $path -Force
                if ($item.PSIsContainer -or $item.Length -ne $entry.SizeBytes -or
                    (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash -ne $entry.Sha256) { throw 'Payload integrity mismatch.' }
            }
            $backup = Join-Path (Split-Path -Parent $Source) ("backup-" + [Guid]::NewGuid().ToString('N'))
            New-Item -Path $backup -ItemType Directory | Out-Null

            Get-ChildItem -LiteralPath $Destination -Force |
                Where-Object { $_.Name -notin $preserve } |
                ForEach-Object { Copy-Item -LiteralPath $_.FullName -Destination $backup -Recurse -Force }

            Get-ChildItem -LiteralPath $Source -Force |
                Where-Object { $_.Name -notin $preserve } |
                ForEach-Object { Copy-Item -LiteralPath $_.FullName -Destination $Destination -Recurse -Force }

            Set-Content -LiteralPath (Join-Path $Destination 'update-success.txt') `
                -Value ("Installed WinState " + $Version + " at " + [DateTimeOffset]::UtcNow.ToString('O')) `
                -Encoding utf8
            Start-Process -FilePath $Executable -WorkingDirectory $Destination
        }
        catch {
            $errorPath = Join-Path (Split-Path -Parent $Source) 'update-error.log'
            New-Item -Path (Split-Path $errorPath) -ItemType Directory -Force | Out-Null
            $_ | Out-String | Set-Content -LiteralPath $errorPath -Encoding utf8
            exit 1
        }
        """;
}
