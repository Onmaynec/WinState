using System.Text;
using WinState.Domain.Security;
using System.Text.Json;
using System.Text.RegularExpressions;
using WinState.Domain.Planning;
using WinState.Providers.EnvironmentVariables;
using WinState.Providers.Features;
using WinState.Providers.Packages;
using WinState.Providers.WindowsSettings;

namespace WinState.App;

public sealed record CaptureCounts(
    int UserVariables,
    int MachineVariables,
    int UserPathEntries,
    int MachinePathEntries,
    int Packages,
    int EnabledFeatures,
    int SkippedSensitiveValues)
{
    public int WindowsSettings { get; init; }
}

public sealed record CaptureReport(
    string ProfilePath,
    string ManifestPath,
    string ProfileName,
    DateTimeOffset CapturedAt,
    string Sha256,
    CaptureCounts Counts,
    IReadOnlyList<string> Diagnostics)
{
    public bool IsComplete { get; init; } = true;
}

public sealed record DriftAction(
    string ActionId,
    string ProviderId,
    string Operation,
    string Risk,
    string Resource,
    bool RequiresAdministrator,
    bool SupportsRollback,
    string Explanation);

public sealed record DriftReport(
    string ProfileName,
    string ProfilePath,
    DateTimeOffset CheckedAt,
    bool IsValid,
    bool IsSupported,
    bool HasDrift,
    int Changes,
    int DestructiveChanges,
    string MaximumRisk,
    IReadOnlyList<DriftAction> Actions,
    IReadOnlyList<string> Diagnostics,
    string? ReportPath)
{
    public IReadOnlyList<ResourceObservation> Resources { get; init; } = [];
    public int MatchedResources => Resources.Count(item => item.Status == ResourceObservation.Matched);
    public int DriftedResources => Resources.Count(item => item.Status == ResourceObservation.Drift);
    public int BlockedResources => Resources.Count(item => item.Status == ResourceObservation.Blocked);
    public int UnknownResources => Resources.Count(item => item.Status == ResourceObservation.Unknown);
    public string Status => !IsValid ? "invalid" : !IsSupported ? "incomplete" : HasDrift ? "drift" : "matched";
}

/// <summary>Создаёт безопасный YAML-снимок текущей Windows-конфигурации.</summary>
public sealed class CaptureWorkflow
{
    private static readonly Regex SafePackageId = new(
        @"^[A-Za-z0-9][A-Za-z0-9._+\-]{1,199}$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly HashSet<string> SupportedPackageSources = new(
        ["winget", "msstore"],
        StringComparer.OrdinalIgnoreCase);
    private static readonly string[] SensitiveMarkers =
    [
        "PASSWORD", "PASSWD", "SECRET", "TOKEN", "APIKEY", "API_KEY",
        "PRIVATE_KEY", "CREDENTIAL", "AUTH", "CONNECTIONSTRING", "CONNECTION_STRING"
    ];

    private readonly IEnvironmentStore _environment;
    private readonly IWingetClient _winget;
    private readonly IWindowsFeatureClient _features;
    private readonly IWindowsSettingsClient? _settings;

    public CaptureWorkflow(
        IEnvironmentStore environment,
        IWingetClient winget,
        IWindowsFeatureClient features, IWindowsSettingsClient? settings = null)
    {
        _environment = environment ?? throw new ArgumentNullException(nameof(environment));
        _winget = winget ?? throw new ArgumentNullException(nameof(winget));
        _features = features ?? throw new ArgumentNullException(nameof(features));
        _settings = settings;
    }

    public async Task<CaptureReport> ExportAsync(
        string outputPath,
        string? profileName,
        CancellationToken cancellationToken, bool includeWindowsSettings = false)
    {
        if (string.IsNullOrWhiteSpace(outputPath))
        {
            throw new ArgumentException("Не указан путь для YAML-снимка.", nameof(outputPath));
        }

        if (!_environment.IsSupported || !_winget.IsSupported || !_features.IsSupported)
        {
            throw new PlatformNotSupportedException(
                "Capture поддерживается в Windows с доступными WinGet и DISM.");
        }

        var fullPath = Path.GetFullPath(outputPath);
        if (string.IsNullOrWhiteSpace(Path.GetExtension(fullPath)))
        {
            fullPath += ".yaml";
        }

        if (!fullPath.EndsWith(".yaml", StringComparison.OrdinalIgnoreCase) && !fullPath.EndsWith(".yml", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Укажите расширение YAML.");
        var manifestPath = fullPath + ".snapshot.json";
        SnapshotFiles.RequireNew(fullPath);
        SnapshotFiles.RequireNew(manifestPath);
        var name = string.IsNullOrWhiteSpace(profileName)
            ? $"Снимок {System.Environment.MachineName}"
            : profileName.Trim();
        if (!SafeLiteral(name)) throw new ArgumentException("Название снимка содержит неподдерживаемые символы или шаблон.");
        var diagnostics = new List<string>();
        var skippedSensitive = 0;

        var userVariables = await ReadVariablesAsync(
            EnvironmentScope.User,
            diagnostics,
            cancellationToken);
        var machineVariables = await ReadVariablesAsync(
            EnvironmentScope.Machine,
            diagnostics,
            cancellationToken);
        userVariables = FilterVariables(userVariables, ref skippedSensitive);
        machineVariables = FilterVariables(machineVariables, ref skippedSensitive);

        var userPath = FilterPaths(await ReadPathAsync(EnvironmentScope.User, diagnostics, cancellationToken), ref skippedSensitive);
        var machinePath = FilterPaths(await ReadPathAsync(EnvironmentScope.Machine, diagnostics, cancellationToken), ref skippedSensitive);
        var complete = diagnostics.Count == 0;
        var discoveredPackages = await _winget.ListInstalledAsync(cancellationToken);
        var packages = discoveredPackages
            .Where(IsCapturablePackage)
            .GroupBy(
                package => $"{package.Source}|{package.Id}",
                StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Select(item => item.Version).Distinct(StringComparer.OrdinalIgnoreCase).Count() == 1)
            .Select(group => group.First())
            .OrderBy(package => package.Id, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var skippedPackages = discoveredPackages.Count - packages.Length;
        var features = await _features.ListAsync(cancellationToken);
        var enabledFeatures = features.Where(feature => feature.Enabled && SafeLiteral(feature.Name)).ToArray();
        if (features.Count(feature => feature.Enabled) != enabledFeatures.Length)
        {
            complete = false;
            diagnostics.Add("Часть компонентов Windows не представима безопасным YAML.");
        }
        var capturedSettings = Array.Empty<WindowsSetting>();
        if (includeWindowsSettings)
        {
            if (_settings is not { IsSupported: true }) throw new PlatformNotSupportedException("Windows Settings недоступен.");
            var inventory = await _settings.CaptureAsync(cancellationToken);
            diagnostics.AddRange(inventory.Diagnostics);
            complete &= inventory.Diagnostics.Count == 0;
            capturedSettings = inventory.Settings.Where(item => SafeLiteral(item.Key) && SafeLiteral(item.Value) &&
                (item.FontFace is null || SafeLiteral(item.FontFace))).ToArray();
            if (capturedSettings.Length != inventory.Settings.Count)
            {
                complete = false;
                diagnostics.Add("Часть Windows Settings не представима безопасным YAML.");
            }
        }

        if (packages.Length > 0)
        {
            diagnostics.Add(
                "WinGet inventory не сообщает scope установки; captured packages используют scope: user и требуют проверки перед apply.");
        }

        if (skippedPackages > 0)
        {
            diagnostics.Add(
                $"Пропущено неоднозначных строк WinGet inventory: {skippedPackages}. Они не записаны в профиль.");
        }

        if (skippedSensitive > 0)
        {
            diagnostics.Add(
                $"Пропущено потенциально секретных или непредставимых переменных/PATH: {skippedSensitive}. Значения не записаны в YAML.");
        }

        var capturedAt = DateTimeOffset.UtcNow;
        var yaml = BuildYaml(
            name,
            capturedAt,
            userVariables,
            machineVariables,
            userPath,
            machinePath,
            packages,
            enabledFeatures, capturedSettings, includeWindowsSettings);

        var yamlBytes = new UTF8Encoding(false).GetBytes(yaml);
        var sha256 = SnapshotFiles.Sha256(yamlBytes);
        var counts = new CaptureCounts(
            userVariables.Count,
            machineVariables.Count,
            userPath.Count,
            machinePath.Count,
            packages.Length,
            enabledFeatures.Length,
            skippedSensitive) { WindowsSettings = capturedSettings.Length };
        var manifest = new
        {
            schemaVersion = 2,
            product = "WinState",
            version = WinStateApplication.Version,
            profileName = name,
            profilePath = fullPath,
            capturedAt,
            computerName = System.Environment.MachineName,
            userName = System.Environment.UserName,
            sha256,
            counts,
            isComplete = complete,
            skippedAmbiguousPackages = skippedPackages,
            diagnostics
        };
        // Каждый файл публикуется независимо. Неполная пара не проходит snapshot verify.
        await SnapshotFiles.WriteNewAsync(fullPath, yamlBytes, cancellationToken);
        await SnapshotFiles.WriteNewAsync(manifestPath, JsonSerializer.SerializeToUtf8Bytes(manifest, SnapshotFiles.JsonOptions), cancellationToken);

        return new CaptureReport(
            fullPath,
            manifestPath,
            name,
            capturedAt,
            sha256,
            counts,
            diagnostics) { IsComplete = complete };
    }

    private async Task<IReadOnlyDictionary<string, string?>> ReadVariablesAsync(
        EnvironmentScope scope,
        ICollection<string> diagnostics,
        CancellationToken cancellationToken)
    {
        try
        {
            return await _environment.ReadVariablesAsync(scope, cancellationToken);
        }
        catch (Exception exception) when (exception is UnauthorizedAccessException or IOException)
        {
            diagnostics.Add(
                $"Не удалось прочитать {EnvironmentProfileMapper.ScopeName(scope)} environment.");
            return new Dictionary<string, string?>();
        }
    }

    private async Task<IReadOnlyList<string>> ReadPathAsync(
        EnvironmentScope scope,
        ICollection<string> diagnostics,
        CancellationToken cancellationToken)
    {
        try
        {
            return await _environment.ReadPathAsync(scope, cancellationToken);
        }
        catch (Exception exception) when (exception is UnauthorizedAccessException or IOException)
        {
            diagnostics.Add(
                $"Не удалось прочитать {EnvironmentProfileMapper.ScopeName(scope)} PATH.");
            return Array.Empty<string>();
        }
    }

    private static IReadOnlyDictionary<string, string?> FilterVariables(
        IReadOnlyDictionary<string, string?> source,
        ref int skippedSensitive)
    {
        var result = new SortedDictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in source)
        {
            if (pair.Key.Equals("Path", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var normalized = pair.Key.Replace('-', '_').ToUpperInvariant();
            var value = pair.Value ?? string.Empty;
            if (!SafeLiteral(pair.Key) || !SafeLiteral(value) || pair.Key.Contains('=') ||
                SensitiveMarkers.Any(marker => normalized.Contains(marker, StringComparison.Ordinal)) ||
                SecretGuard.IsSensitiveName(pair.Key) || SecretGuard.LooksSensitiveValue(value))
            {
                skippedSensitive++;
                continue;
            }

            result[pair.Key] = value;
        }

        return result;
    }

    private static bool IsCapturablePackage(WingetInstalledPackage package)
    {
        var id = package.Id.Trim();
        var source = package.Source.Trim();
        return SupportedPackageSources.Contains(source)
            && SafePackageId.IsMatch(id)
            && id.Any(char.IsLetter)
            && SafeLiteral(package.Version) && SafeLiteral(package.Id) && SafeLiteral(package.Source)
            && !package.Version.Equals("latest", StringComparison.OrdinalIgnoreCase)
            && !package.Version.Equals("Unknown", StringComparison.OrdinalIgnoreCase);
    }

    private static string BuildYaml(
        string profileName,
        DateTimeOffset capturedAt,
        IReadOnlyDictionary<string, string?> userVariables,
        IReadOnlyDictionary<string, string?> machineVariables,
        IReadOnlyList<string> userPath,
        IReadOnlyList<string> machinePath,
        IReadOnlyList<WingetInstalledPackage> packages,
        IReadOnlyList<WindowsFeatureState> enabledFeatures, IReadOnlyList<WindowsSetting> settings, bool includeSettings)
    {
        var yaml = new StringBuilder();
        yaml.AppendLine(includeSettings ? "schemaVersion: 2" : "schemaVersion: 1");
        yaml.AppendLine();
        yaml.AppendLine("metadata:");
        yaml.AppendLine($"  name: {Quote(profileName)}");
        yaml.AppendLine(
            $"  description: {Quote($"Снимок состояния, созданный WinState {WinStateApplication.Version} {capturedAt:O}")}");
        yaml.AppendLine("  author: \"WinState Capture\"");
        yaml.AppendLine("  profileVersion: 1");
        yaml.AppendLine();
        yaml.AppendLine("settings:");
        yaml.AppendLine("  strictMode: true");
        yaml.AppendLine("  removeUnmanagedPackages: false");
        yaml.AppendLine("  allowReboot: false");
        yaml.AppendLine();
        yaml.AppendLine("environment:");
        AppendMap(yaml, "user", userVariables);
        AppendMap(yaml, "machine", machineVariables);
        AppendPath(yaml, "userPath", userPath);
        AppendPath(yaml, "machinePath", machinePath);
        yaml.AppendLine();

        if (packages.Count == 0)
        {
            yaml.AppendLine("packages: []");
        }
        else
        {
            yaml.AppendLine("packages:");
            foreach (var package in packages)
            {
                yaml.AppendLine($"  - id: {Quote(package.Id)}");
                yaml.AppendLine("    state: present");
                yaml.AppendLine($"    version: {Quote(package.Version)}");
                yaml.AppendLine($"    source: {Quote(package.Source)}");
                yaml.AppendLine("    scope: user");
                yaml.AppendLine("    allowUpgrade: false");
                yaml.AppendLine("    mayRequireReboot: false");
            }
        }

        yaml.AppendLine();
        if (enabledFeatures.Count == 0)
        {
            yaml.AppendLine("features: []");
        }
        else
        {
            yaml.AppendLine("features:");
            foreach (var feature in enabledFeatures.OrderBy(item => item.Name, StringComparer.OrdinalIgnoreCase))
            {
                yaml.AppendLine($"  - name: {Quote(feature.Name)}");
                yaml.AppendLine("    state: enabled");
                yaml.AppendLine("    includeParents: true");
            }
        }

        if (includeSettings) AppendWindowsSettings(yaml, settings);
        return yaml.ToString();
    }

    private static void AppendMap(
        StringBuilder yaml,
        string section,
        IReadOnlyDictionary<string, string?> values)
    {
        if (values.Count == 0)
        {
            yaml.AppendLine($"  {section}: {{}}");
            return;
        }

        yaml.AppendLine($"  {section}:");
        foreach (var pair in values.OrderBy(item => item.Key, StringComparer.OrdinalIgnoreCase))
        {
            yaml.AppendLine($"    {Quote(pair.Key)}: {Quote(pair.Value ?? string.Empty)}");
        }
    }

    private static void AppendPath(
        StringBuilder yaml,
        string section,
        IReadOnlyList<string> entries)
    {
        var uniqueEntries = entries
            .Where(entry => !string.IsNullOrWhiteSpace(entry))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (uniqueEntries.Length == 0)
        {
            yaml.AppendLine($"  {section}: []");
            return;
        }

        yaml.AppendLine($"  {section}:");
        foreach (var entry in uniqueEntries)
        {
            yaml.AppendLine($"    - path: {Quote(entry)}");
            yaml.AppendLine("      state: present");
            yaml.AppendLine("      position: preserve");
        }
    }

    private static string Quote(string value)
        => $"\"{value.Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("\"", "\\\"", StringComparison.Ordinal)
            .Replace("\r", "\\r", StringComparison.Ordinal)
            .Replace("\n", "\\n", StringComparison.Ordinal)
            .Replace("\t", "\\t", StringComparison.Ordinal)}\"";

    private static bool SafeLiteral(string value) => !string.IsNullOrWhiteSpace(value) && value == value.Trim() &&
        !value.Contains("{{", StringComparison.Ordinal) && !value.Contains("${", StringComparison.Ordinal) &&
        !value.Any(char.IsControl);

    private static IReadOnlyList<string> FilterPaths(IReadOnlyList<string> paths, ref int skipped)
    {
        var result = new List<string>();
        foreach (var path in paths)
        {
            // Относительный PATH зависит от cwd; подстановка %VAR% может раскрыть секрет.
            if (!SafeLiteral(path) || path.Contains('%') || (!Path.IsPathFullyQualified(path) &&
                !Regex.IsMatch(path, @"^(?:[A-Za-z]:[\\/]|\\\\)"))) { skipped++; continue; }
            if (!result.Contains(path, StringComparer.OrdinalIgnoreCase)) result.Add(path);
        }
        return result;
    }

    private static void AppendWindowsSettings(StringBuilder yaml, IReadOnlyList<WindowsSetting> settings)
    {
        yaml.AppendLine();
        yaml.AppendLine(settings.Count == 0 ? "windowsSettings: {}" : "windowsSettings:");
        foreach (var group in settings.GroupBy(item => item.Kind).OrderBy(group => group.Key, StringComparer.Ordinal))
        {
            var section = group.Key == WindowsSettingsProfile.Font ? "fonts" : group.Key;
            yaml.AppendLine($"  {section}:");
            foreach (var setting in group.OrderBy(item => item.Key, StringComparer.OrdinalIgnoreCase))
            {
                WindowsSettingsProfile.Validate(setting);
                switch (setting.Kind)
                {
                    case WindowsSettingsProfile.Power:
                        yaml.AppendLine($"    activeScheme: {Quote(setting.Value)}"); break;
                    case WindowsSettingsProfile.Network:
                        var parts = setting.Key.Split('/');
                        yaml.AppendLine($"    - adapterId: {Quote(parts[0])}");
                        yaml.AppendLine($"      family: {parts[1]}");
                        yaml.AppendLine($"      metric: {Quote(setting.Value)}"); break;
                    case WindowsSettingsProfile.Terminal:
                        yaml.AppendLine($"    - id: {Quote(setting.Key)}");
                        yaml.AppendLine($"      shell: {setting.Value}");
                        yaml.AppendLine($"      fontFace: {Quote(setting.FontFace!)}");
                        yaml.AppendLine($"      fontSize: {setting.FontSize}"); break;
                    case WindowsSettingsProfile.Font:
                        yaml.AppendLine($"    - name: {Quote(setting.Key)}"); break;
                }
            }
        }
    }

}

/// <summary>Преобразует Unified Apply Plan в машинно-читаемый отчёт об отклонениях.</summary>
public sealed class DriftWorkflow
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private readonly UnifiedApplyWorkflow _unified;

    public DriftWorkflow(UnifiedApplyWorkflow unified)
    {
        _unified = unified ?? throw new ArgumentNullException(nameof(unified));
    }

    public async Task<DriftReport> CheckAsync(
        string profilePath,
        IReadOnlyDictionary<string, string>? variables,
        IReadOnlyDictionary<string, string?> environment,
        string? reportPath,
        CancellationToken cancellationToken)
    {
        var plan = await _unified.ObserveAsync(profilePath, variables, environment, cancellationToken);
        var actions = plan.Plan.OrderedActions.Select(action => new DriftAction(
            action.Id,
            action.ProviderId,
            action.Operation.ToString(),
            action.Risk.ToString(),
            DisplayResource(action),
            action.RequiresAdministrator,
            action.SupportsRollback,
            action.Explanation)).ToArray();
        var diagnostics = plan.Validation.Issues
            .Select(issue => $"{issue.Path}: {issue.Message} ({issue.Code})")
            .Concat(plan.Diagnostics.Select(item => $"{item.Code}: {item.Message}"))
            .ToArray();
        var destructive = plan.Plan.OrderedActions.Count(action => action.Operation is
            ActionType.Remove or ActionType.Uninstall or ActionType.Disable or ActionType.Stop);
        var report = new DriftReport(
            plan.Loaded.Profile.Metadata.Name,
            Path.GetFullPath(profilePath),
            DateTimeOffset.UtcNow,
            plan.Validation.IsValid,
            plan.IsSupported,
            plan.Validation.IsValid && plan.Observations.Any(item => item.Status is ResourceObservation.Drift or ResourceObservation.Blocked),
            actions.Length,
            destructive,
            plan.Plan.MaximumRisk.ToString(),
            actions,
            diagnostics,
            null) { Resources = plan.Observations };

        if (!string.IsNullOrWhiteSpace(reportPath))
        {
            var fullReportPath = Path.GetFullPath(reportPath);
            report = report with { ReportPath = fullReportPath };
            await SnapshotFiles.WriteNewAsync(fullReportPath, JsonSerializer.SerializeToUtf8Bytes(report, JsonOptions), cancellationToken);
        }

        return report;
    }

    private static string DisplayResource(PlannedAction action)
    {
        foreach (var property in new[] { "id", "name", "path" })
        {
            if (action.Resource.Properties.TryGetValue(property, out var value)
                && !string.IsNullOrWhiteSpace(value.Value))
            {
                return value.Value!;
            }
        }

        return action.Resource.Identity;
    }
}
