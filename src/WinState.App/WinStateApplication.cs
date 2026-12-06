using System.Collections;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using WinState.Apply;
using WinState.App.Diagnostics;
using WinState.Core.Planning;
using WinState.Core.Profiles;
using WinState.Infrastructure.Configuration;
using WinState.Providers.EnvironmentVariables;
using WinState.Providers.Features;
using WinState.Providers.Packages;
using WinState.Providers.SystemControl;
using WinState.Providers.WindowsSettings;
using WinState.Storage;

namespace WinState.App;

public sealed record ProfileCatalogEntry(
    string Name,
    string Path,
    long SizeBytes,
    DateTimeOffset ModifiedAt);

/// <summary>Композиционный корень и фасад прикладных сценариев WinState.</summary>
public sealed class WinStateApplication : IAsyncDisposable
{
    public static string Version { get; } = typeof(WinStateApplication).Assembly.GetName().Version!.ToString(3);

    private readonly ServiceProvider _services;

    private WinStateApplication(ServiceProvider services, WinStateOptions options)
    {
        _services = services;
        Options = options;
    }

    public WinStateOptions Options { get; }

    public OfflineCache Cache => new(Options.HomeDirectory);

    public bool IsEnvironmentProviderSupported
        => _services.GetRequiredService<EnvironmentWorkflow>().IsSupported;

    public IReadOnlyCollection<string> RegisteredApplyProviders
        => _services.GetRequiredService<UnifiedApplyWorkflow>().RegisteredProviders;

    public static WinStateApplication Create(
        string? homeOverride = null,
        string? currentDirectory = null,
        IReadOnlyDictionary<string, string?>? environment = null,
        bool quiet = false)
    {
        var options = WinStateSettingsLoader.Load(homeOverride, currentDirectory, environment);
        var services = new ServiceCollection();
        services.AddSingleton(options);
        services.AddLogging(builder =>
        {
            builder.SetMinimumLevel(options.MinimumLogLevel);
            if (!quiet)
            {
                builder.AddSimpleConsole(console =>
                {
                    console.SingleLine = true;
                    console.TimestampFormat = "HH:mm:ss ";
                });
            }
        });
        services.AddSingleton<ProfileEngine>();
        services.AddSingleton<ProfileValidator>();
        services.AddSingleton<WindowsSystemProfileLoader>();
        services.AddSingleton<DependencyGraph>();
        services.AddSingleton<SqliteStateStore>();
        services.AddSingleton<TransactionHistoryStore>();

        services.AddSingleton<IEnvironmentStore, WindowsEnvironmentStore>();
        services.AddSingleton<EnvironmentStateProvider>();
        services.AddSingleton<EnvironmentWorkflow>();

        services.AddSingleton<IWingetClient, ProcessWingetClient>();
        services.AddSingleton<WingetPackageProvider>();
        services.AddSingleton<IWindowsFeatureClient, DismWindowsFeatureClient>();
        services.AddSingleton<WindowsFeatureProvider>();
        services.AddSingleton<IWindowsSystemClient>(_ => WindowsSystemClientFactory.Create());
        services.AddSingleton<WindowsSystemProvider>();
        services.AddSingleton<IWindowsSettingsClient, WindowsSettingsClient>();
        services.AddSingleton<WindowsSettingsProvider>();

        services.AddSingleton<IApplyProviderExecutor, EnvironmentApplyExecutor>();
        services.AddSingleton<IApplyProviderExecutor, WingetApplyExecutor>();
        services.AddSingleton<IApplyProviderExecutor, WindowsFeatureApplyExecutor>();
        services.AddSingleton<IApplyProviderExecutor, WindowsSystemApplyExecutor>();
        services.AddSingleton<IApplyProviderExecutor, WindowsSettingsApplyExecutor>();
        services.AddSingleton<IApplyProviderExecutor>(provider => provider.GetRequiredService<WorkspaceControlWorkflow>().CreateExecutor());
        services.AddSingleton<ApplyEngine>();
        services.AddSingleton<UnifiedApplyWorkflow>();
        services.AddSingleton<CaptureWorkflow>();
        services.AddSingleton<DriftWorkflow>();
        services.AddSingleton(provider => new SnapshotHistory(provider.GetRequiredService<UnifiedApplyWorkflow>(), options.HomeDirectory));
        services.AddSingleton(_ => new WorkspaceControlWorkflow(options.HomeDirectory));
        services.AddSingleton(_ => new UpdateBackupRestoreWorkflow(options.HomeDirectory));
        services.AddSingleton<DoctorService>();
        return new WinStateApplication(services.BuildServiceProvider(), options);
    }

    public async Task<(
        LoadedProfile Loaded,
        ProfileValidationResult Validation)> ValidateProfileAsync(
        string path,
        IReadOnlyDictionary<string, string>? variables,
        CancellationToken cancellationToken)
    {
        var engine = _services.GetRequiredService<ProfileEngine>();
        var validator = _services.GetRequiredService<ProfileValidator>();
        var loaded = await engine.LoadAsync(
            path,
            new ProfileLoadOptions(variables, ReadEnvironment()),
            cancellationToken);
        _ = _services.GetRequiredService<WindowsSystemProfileLoader>().Load(loaded);
        _ = WindowsSettingsProfile.Load(loaded);
        return (loaded, validator.Validate(loaded.Profile));
    }

    public Task<(LoadedProfile Loaded, ProfileValidationResult Validation)> ValidateProfileAsync(
        string path,
        CancellationToken cancellationToken)
        => ValidateProfileAsync(path, null, cancellationToken);

    public async Task<LoadedProfile> LoadProfileForToolsAsync(string path,
        IReadOnlyDictionary<string, string>? variables, bool ignoreLock, bool requireLock,
        bool allowMissingSecrets, CancellationToken cancellationToken)
    {
        var loaded = await _services.GetRequiredService<ProfileEngine>().LoadAsync(path,
            new ProfileLoadOptions(variables, ReadEnvironment(), ignoreLock, requireLock, allowMissingSecrets),
            cancellationToken);
        var validation = _services.GetRequiredService<ProfileValidator>().Validate(loaded.Profile);
        if (!validation.IsValid)
            throw new InvalidDataException(string.Join("; ", validation.Issues.Select(issue => issue.Message)));
        _ = _services.GetRequiredService<WindowsSystemProfileLoader>().Load(loaded);
        _ = WindowsSettingsProfile.Load(loaded);
        return loaded;
    }

    public Task<CaptureReport> CaptureAsync(
        string outputPath,
        string? profileName,
        CancellationToken cancellationToken, bool includeWindowsSettings = false)
        => _services.GetRequiredService<CaptureWorkflow>()
            .ExportAsync(outputPath, profileName, cancellationToken, includeWindowsSettings);

    public Task<SnapshotRecord> RecordSnapshotAsync(string profilePath, IReadOnlyDictionary<string, string>? variables, CancellationToken token)
        => _services.GetRequiredService<SnapshotHistory>().RecordAsync(profilePath, variables, ReadEnvironment(), token);

    public Task<IReadOnlyList<SnapshotRecord>> ListSnapshotsAsync(CancellationToken token)
        => _services.GetRequiredService<SnapshotHistory>().ListAsync(token);

    public Task<SnapshotRecord> ReadSnapshotAsync(string id, CancellationToken token)
        => _services.GetRequiredService<SnapshotHistory>().ReadAsync(id, token);

    public Task<SnapshotComparison> CompareSnapshotsAsync(string before, string after, string? reportPath, CancellationToken token)
        => _services.GetRequiredService<SnapshotHistory>().CompareAsync(before, after, reportPath, token);

    public Task<DriftReport> CheckDriftAsync(
        string profilePath,
        IReadOnlyDictionary<string, string>? variables,
        string? reportPath,
        CancellationToken cancellationToken)
        => _services.GetRequiredService<DriftWorkflow>()
            .CheckAsync(
                profilePath,
                variables,
                ReadEnvironment(),
                reportPath,
                cancellationToken);

    public Task<WorkspaceValidationReport> ValidateWorkspaceAsync(
        string manifestPath,
        CancellationToken cancellationToken, IReadOnlyDictionary<string, string>? variables = null)
        => _services.GetRequiredService<WorkspaceControlWorkflow>()
            .ValidateAsync(manifestPath, cancellationToken, new ProfileLoadOptions(variables, ReadEnvironment()));

    public Task<WorkspacePlanReport> PlanWorkspaceAsync(
        string manifestPath,
        string? reportDirectory,
        CancellationToken cancellationToken, IReadOnlyDictionary<string, string>? variables = null)
        => _services.GetRequiredService<WorkspaceControlWorkflow>()
            .PlanAsync(manifestPath, reportDirectory, cancellationToken, new ProfileLoadOptions(variables, ReadEnvironment()));

    public Task<WorkspaceExecutionReport> ApplyWorkspaceAsync(
        string manifestPath,
        bool allowPowerShellModules,
        bool allowDelete,
        string? reportDirectory,
        CancellationToken cancellationToken, IReadOnlyDictionary<string, string>? variables = null)
        => _services.GetRequiredService<WorkspaceControlWorkflow>()
            .ApplyAsync(
                manifestPath,
                allowPowerShellModules,
                allowDelete,
                reportDirectory,
                cancellationToken, new ProfileLoadOptions(variables, ReadEnvironment()));

    public Task<WorkspaceReviewReport> ReviewWorkspaceAsync(
        string manifestPath, string? reportDirectory, CancellationToken cancellationToken,
        IReadOnlyDictionary<string, string>? variables = null)
        => _services.GetRequiredService<WorkspaceControlWorkflow>().ReviewAsync(manifestPath, reportDirectory,
            cancellationToken, new ProfileLoadOptions(variables, ReadEnvironment()));

    public Task<WorkspaceExecutionReport> ApplyReviewedWorkspaceAsync(
        string manifestPath, string fingerprint, bool allowModules, bool allowDelete, string? reportDirectory,
        CancellationToken cancellationToken, IReadOnlyDictionary<string, string>? variables = null)
        => _services.GetRequiredService<WorkspaceControlWorkflow>().ApplyReviewedAsync(
            manifestPath, fingerprint, allowModules, allowDelete, reportDirectory, cancellationToken,
            new ProfileLoadOptions(variables, ReadEnvironment()));

    public Task<WorkspaceRollbackReport> RollbackWorkspaceAsync(
        string transactionPath,
        CancellationToken cancellationToken)
        => _services.GetRequiredService<WorkspaceControlWorkflow>()
            .RollbackAsync(transactionPath, cancellationToken);

    public Task<WorkspaceStatusReport> GetWorkspaceStatusAsync(
        CancellationToken cancellationToken)
        => _services.GetRequiredService<WorkspaceControlWorkflow>()
            .GetStatusAsync(cancellationToken);

    public Task<UpdateRestorePreparationReport> PrepareUpdateRestoreAsync(
        string backupDirectory,
        string? installDirectory,
        bool launch,
        CancellationToken cancellationToken)
        => _services.GetRequiredService<UpdateBackupRestoreWorkflow>()
            .PrepareAsync(backupDirectory, installDirectory, launch, cancellationToken);

    public Task<EnvironmentStatusReport> GetEnvironmentStatusAsync(
        CancellationToken cancellationToken)
        => _services.GetRequiredService<EnvironmentWorkflow>()
            .GetStatusAsync(cancellationToken);

    public Task<EnvironmentPlanReport> PlanEnvironmentAsync(
        string profilePath,
        IReadOnlyDictionary<string, string>? variables,
        CancellationToken cancellationToken)
        => _services.GetRequiredService<EnvironmentWorkflow>()
            .PlanAsync(profilePath, variables, ReadEnvironment(), cancellationToken);

    public Task<EnvironmentExecutionReport> ApplyEnvironmentAsync(
        string profilePath,
        IReadOnlyDictionary<string, string>? variables,
        bool allowMachineScope,
        bool automaticRollback,
        CancellationToken cancellationToken)
        => _services.GetRequiredService<EnvironmentWorkflow>()
            .ApplyAsync(
                profilePath,
                variables,
                ReadEnvironment(),
                allowMachineScope,
                automaticRollback,
                cancellationToken);

    public Task<IReadOnlyList<EnvironmentCheckpointEntry>> ListEnvironmentCheckpointsAsync(
        CancellationToken cancellationToken)
        => _services.GetRequiredService<EnvironmentWorkflow>()
            .ListCheckpointsAsync(cancellationToken);

    public Task<EnvironmentExecutionReport> RollbackEnvironmentAsync(
        string checkpointPath,
        CancellationToken cancellationToken)
        => _services.GetRequiredService<EnvironmentWorkflow>()
            .RollbackAsync(checkpointPath, cancellationToken);

    public Task<UnifiedApplyPlanReport> PlanUnifiedApplyAsync(
        string profilePath,
        IReadOnlyDictionary<string, string>? variables,
        CancellationToken cancellationToken)
        => _services.GetRequiredService<UnifiedApplyWorkflow>()
            .PlanAsync(profilePath, variables, ReadEnvironment(), cancellationToken);

    public Task<ApplyEngineReport> ApplyUnifiedAsync(
        string profilePath,
        IReadOnlyDictionary<string, string>? variables,
        ApplyEngineOptions options,
        bool isElevated,
        CancellationToken cancellationToken)
        => _services.GetRequiredService<UnifiedApplyWorkflow>()
            .ApplyAsync(
                profilePath,
                variables,
                ReadEnvironment(),
                options,
                isElevated,
                cancellationToken);

    public Task<ApplyEngineReport> ApplyReviewedUnifiedAsync(
        string profilePath, IReadOnlyDictionary<string, string>? variables, string fingerprint,
        ApplyEngineOptions options, CancellationToken cancellationToken)
        => _services.GetRequiredService<UnifiedApplyWorkflow>().ApplyReviewedAsync(
            profilePath, variables, ReadEnvironment(), fingerprint, options,
            ApplyEngine.IsAdministrator(), cancellationToken);

    public Task<ApplyEngineReport> ResumeUnifiedApplyAsync(
        string manifestPath,
        CancellationToken cancellationToken)
        => _services.GetRequiredService<UnifiedApplyWorkflow>()
            .ResumeAsync(manifestPath, cancellationToken);

    public Task<ApplyEngineReport> RollbackUnifiedApplyAsync(
        string manifestPath,
        CancellationToken cancellationToken)
        => _services.GetRequiredService<UnifiedApplyWorkflow>()
            .RollbackAsync(manifestPath, cancellationToken);

    public Task<IReadOnlyList<ApplyTransactionManifest>> ListTransactionsAsync(CancellationToken cancellationToken)
        => _services.GetRequiredService<UnifiedApplyWorkflow>().ListTransactionsAsync(cancellationToken);

    public Task<ApplyTransactionManifest> InspectTransactionAsync(string id, CancellationToken cancellationToken)
        => _services.GetRequiredService<UnifiedApplyWorkflow>().InspectAsync(id, cancellationToken);

    public Task<ApplyTransactionManifest> RecoverTransactionAsync(string id, CancellationToken cancellationToken)
        => _services.GetRequiredService<UnifiedApplyWorkflow>().RecoverAsync(id, cancellationToken);

    public Task<ApplyTransactionManifest> AcknowledgeTransactionAsync(string id, CancellationToken cancellationToken)
        => _services.GetRequiredService<UnifiedApplyWorkflow>().AcknowledgeAsync(id, cancellationToken);

    public string TransactionPath(string id)
        => _services.GetRequiredService<UnifiedApplyWorkflow>().TransactionPath(id);

    public Task<UnifiedApplyStatusReport> GetUnifiedApplyStatusAsync(
        CancellationToken cancellationToken)
        => _services.GetRequiredService<UnifiedApplyWorkflow>()
            .GetStatusAsync(cancellationToken);

    public Task<SystemProvidersStatusReport> GetSystemProvidersStatusAsync(
        CancellationToken cancellationToken)
        => _services.GetRequiredService<UnifiedApplyWorkflow>()
            .GetProvidersStatusAsync(cancellationToken);

    public Task<WindowsSettingsInventory> GetWindowsSettingsInventoryAsync(CancellationToken cancellationToken)
        => _services.GetRequiredService<WindowsSettingsProvider>().GetInventoryAsync(cancellationToken);

    public Task<DoctorReport> RunDoctorAsync(CancellationToken cancellationToken)
        => _services.GetRequiredService<DoctorService>().RunAsync(cancellationToken);

    public Task InitializeStorageAsync(CancellationToken cancellationToken)
        => _services.GetRequiredService<SqliteStateStore>().InitializeAsync(cancellationToken);

    public Task<StorageStatus> GetStorageStatusAsync(CancellationToken cancellationToken)
        => _services.GetRequiredService<SqliteStateStore>().GetStatusAsync(cancellationToken);

    public Task<IReadOnlyCollection<string>> GetStorageTablesAsync(CancellationToken cancellationToken)
        => _services.GetRequiredService<SqliteStateStore>().ListTablesAsync(cancellationToken);

    public Task<IReadOnlyList<ProfileCatalogEntry>> ListProfilesAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!Directory.Exists(Options.ProfilesDirectory))
        {
            return Task.FromResult<IReadOnlyList<ProfileCatalogEntry>>(Array.Empty<ProfileCatalogEntry>());
        }

        var entries = Directory
            .EnumerateFiles(Options.ProfilesDirectory, "*.*", SearchOption.AllDirectories)
            .Where(path => path.EndsWith(".yaml", StringComparison.OrdinalIgnoreCase)
                || path.EndsWith(".yml", StringComparison.OrdinalIgnoreCase))
            .Select(path =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                var info = new FileInfo(path);
                return new ProfileCatalogEntry(
                    System.IO.Path.GetFileNameWithoutExtension(path),
                    info.FullName,
                    info.Length,
                    info.LastWriteTimeUtc);
            })
            .OrderBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(entry => entry.Path, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        return Task.FromResult<IReadOnlyList<ProfileCatalogEntry>>(entries);
    }

    public ValueTask DisposeAsync() => _services.DisposeAsync();

    private static IReadOnlyDictionary<string, string?> ReadEnvironment()
    {
        var values = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (DictionaryEntry entry in Environment.GetEnvironmentVariables())
        {
            if (entry.Key is string key)
            {
                values[key] = entry.Value?.ToString();
            }
        }

        return values;
    }
}
