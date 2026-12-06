using System.Text.Json;
using WinState.Apply;
using WinState.Core.Profiles;
using WinState.Domain.Planning;
using WinState.Domain.Configuration;
using WinState.Domain.Providers;
using WinState.Infrastructure.Configuration;
using WinState.Providers.EnvironmentVariables;
using WinState.Providers.Features;
using WinState.Providers.Packages;
using WinState.Providers.SystemControl;
using WinState.Providers.WindowsSettings;
using WinState.Storage;

namespace WinState.App;

public sealed record UnifiedApplyPlanReport(
    LoadedProfile Loaded,
    ProfileValidationResult Validation,
    UnifiedApplyPlan Plan,
    IReadOnlyCollection<ProviderDiagnostic> Diagnostics,
    bool IsSupported)
{
    public IReadOnlyList<ResourceObservation> Observations { get; init; } = [];
}

public sealed record UnifiedApplyStatusReport(
    IReadOnlyCollection<string> RegisteredProviders,
    int Transactions,
    int ResumableTransactions,
    int RebootPendingTransactions,
    IReadOnlyList<ApplyTransactionManifest> RecentTransactions);

public sealed record SystemProvidersStatusReport(
    bool EnvironmentSupported,
    bool WingetSupported,
    bool FeaturesSupported,
    int InstalledPackages,
    int PackagesWithUpdates,
    int EnabledFeatures,
    int DisabledFeatures,
    IReadOnlyCollection<ProviderDiagnostic> Diagnostics);

public sealed class EnvironmentApplyExecutor : IApplyProviderExecutor
{
    private readonly EnvironmentStateProvider _provider;

    public EnvironmentApplyExecutor(EnvironmentStateProvider provider)
    {
        _provider = provider ?? throw new ArgumentNullException(nameof(provider));
    }

    public string ProviderId => EnvironmentProfileMapper.ProviderId;
    public bool IsSupported => _provider.IsSupported;
    public Task ValidateBeforeApplyAsync(PlannedAction action, ProviderExecutionContext context, CancellationToken cancellationToken)
        => ProviderRevalidation.ValidateAsync(_provider, action, context, cancellationToken);
    public Task<RollbackPreparationResult> PrepareRollbackAsync(PlannedAction action, ProviderExecutionContext context, CancellationToken cancellationToken) => _provider.PrepareRollbackAsync(action, context, cancellationToken);
    public Task<ActionExecutionResult> ApplyAsync(PlannedAction action, ProviderExecutionContext context, CancellationToken cancellationToken) => _provider.ApplyAsync(action, context, cancellationToken);
    public Task<VerificationResult> VerifyAsync(PlannedAction action, ProviderExecutionContext context, CancellationToken cancellationToken) => _provider.VerifyAsync(action, context, cancellationToken);
    public Task<RollbackExecutionResult> RollbackAsync(RollbackAction action, ProviderExecutionContext context, CancellationToken cancellationToken) => _provider.RollbackAsync(action, context, cancellationToken);
}

public sealed class WingetApplyExecutor : IApplyProviderExecutor
{
    private readonly WingetPackageProvider _provider;

    public WingetApplyExecutor(WingetPackageProvider provider)
    {
        _provider = provider ?? throw new ArgumentNullException(nameof(provider));
    }

    public string ProviderId => WingetProfileMapper.ProviderId;
    public bool IsSupported => _provider.IsSupported;
    public Task ValidateBeforeApplyAsync(PlannedAction action, ProviderExecutionContext context, CancellationToken cancellationToken)
        => ProviderRevalidation.ValidateAsync(_provider, action, context, cancellationToken);
    public Task<RollbackPreparationResult> PrepareRollbackAsync(PlannedAction action, ProviderExecutionContext context, CancellationToken cancellationToken) => _provider.PrepareRollbackAsync(action, context, cancellationToken);
    public Task<ActionExecutionResult> ApplyAsync(PlannedAction action, ProviderExecutionContext context, CancellationToken cancellationToken) => _provider.ApplyAsync(action, context, cancellationToken);
    public Task<VerificationResult> VerifyAsync(PlannedAction action, ProviderExecutionContext context, CancellationToken cancellationToken) => _provider.VerifyAsync(action, context, cancellationToken);
    public Task<RollbackExecutionResult> RollbackAsync(RollbackAction action, ProviderExecutionContext context, CancellationToken cancellationToken) => _provider.RollbackAsync(action, context, cancellationToken);
}

public sealed class WindowsFeatureApplyExecutor : IApplyProviderExecutor
{
    private readonly WindowsFeatureProvider _provider;

    public WindowsFeatureApplyExecutor(WindowsFeatureProvider provider)
    {
        _provider = provider ?? throw new ArgumentNullException(nameof(provider));
    }

    public string ProviderId => WindowsFeatureProfileMapper.ProviderId;
    public bool IsSupported => _provider.IsSupported;
    public Task ValidateBeforeApplyAsync(PlannedAction action, ProviderExecutionContext context, CancellationToken cancellationToken)
        => ProviderRevalidation.ValidateAsync(_provider, action, context, cancellationToken);
    public Task<RollbackPreparationResult> PrepareRollbackAsync(PlannedAction action, ProviderExecutionContext context, CancellationToken cancellationToken) => _provider.PrepareRollbackAsync(action, context, cancellationToken);
    public Task<ActionExecutionResult> ApplyAsync(PlannedAction action, ProviderExecutionContext context, CancellationToken cancellationToken) => _provider.ApplyAsync(action, context, cancellationToken);
    public Task<VerificationResult> VerifyAsync(PlannedAction action, ProviderExecutionContext context, CancellationToken cancellationToken) => _provider.VerifyAsync(action, context, cancellationToken);
    public Task<RollbackExecutionResult> RollbackAsync(RollbackAction action, ProviderExecutionContext context, CancellationToken cancellationToken) => _provider.RollbackAsync(action, context, cancellationToken);
}

public sealed class WindowsSystemApplyExecutor : IApplyProviderExecutor
{
    private readonly WindowsSystemProvider _provider;

    public WindowsSystemApplyExecutor(WindowsSystemProvider provider)
    {
        _provider = provider ?? throw new ArgumentNullException(nameof(provider));
    }

    public string ProviderId => WindowsSystemProfileMapper.ProviderId;
    public bool IsSupported => _provider.IsSupported;
    public Task ValidateBeforeApplyAsync(PlannedAction action, ProviderExecutionContext context, CancellationToken cancellationToken)
        => ProviderRevalidation.ValidateAsync(_provider, action, context, cancellationToken);
    public Task<RollbackPreparationResult> PrepareRollbackAsync(PlannedAction action, ProviderExecutionContext context, CancellationToken cancellationToken) => _provider.PrepareRollbackAsync(action, context, cancellationToken);
    public Task<ActionExecutionResult> ApplyAsync(PlannedAction action, ProviderExecutionContext context, CancellationToken cancellationToken) => _provider.ApplyAsync(action, context, cancellationToken);
    public Task<VerificationResult> VerifyAsync(PlannedAction action, ProviderExecutionContext context, CancellationToken cancellationToken) => _provider.VerifyAsync(action, context, cancellationToken);
    public Task<RollbackExecutionResult> RollbackAsync(RollbackAction action, ProviderExecutionContext context, CancellationToken cancellationToken) => _provider.RollbackAsync(action, context, cancellationToken);
}

public sealed class WindowsSettingsApplyExecutor(WindowsSettingsProvider provider) : IApplyProviderExecutor
{
    public string ProviderId => provider.Id;
    public bool IsSupported => provider.IsSupported;
    public Task ValidateBeforeApplyAsync(PlannedAction action, ProviderExecutionContext context, CancellationToken cancellationToken)
        => provider.ValidateBeforeApplyAsync(action, cancellationToken);
    public Task ValidateCheckpointAsync(PlannedAction action, string backupReference, CancellationToken cancellationToken)
        => provider.ValidateCheckpointAsync(action, backupReference, cancellationToken);
    public Task<RollbackPreparationResult> PrepareRollbackAsync(PlannedAction action, ProviderExecutionContext context, CancellationToken cancellationToken)
        => provider.PrepareRollbackAsync(action, context, cancellationToken);
    public Task<ActionExecutionResult> ApplyAsync(PlannedAction action, ProviderExecutionContext context, CancellationToken cancellationToken)
        => provider.ApplyAsync(action, context, cancellationToken);
    public Task<VerificationResult> VerifyAsync(PlannedAction action, ProviderExecutionContext context, CancellationToken cancellationToken)
        => provider.VerifyAsync(action, context, cancellationToken);
    public Task<RollbackExecutionResult> RollbackAsync(RollbackAction action, ProviderExecutionContext context, CancellationToken cancellationToken)
        => provider.RollbackAsync(action, context, cancellationToken);
}

/// <summary>Собирает Environment, WinGet, Optional Features и Windows System Control в одну транзакцию.</summary>
internal static class ProviderRevalidation
{
    public static async Task ValidateAsync(IStateProvider provider, PlannedAction action,
        ProviderExecutionContext context, CancellationToken cancellationToken)
    {
        var discovery = await provider.DiscoverAsync(new ProviderContext(
            context.TransactionId, context.IsElevated, context.BackupDirectory), cancellationToken);
        if (discovery.Diagnostics.Any(item => item.Code.Contains("failed", StringComparison.OrdinalIgnoreCase)
            || !item.IsWarning))
            throw new InvalidOperationException($"Не удалось повторно проверить provider {provider.Id}.");
        var plan = await provider.PlanAsync(new DesiredProviderState([action.Resource]),
            new CurrentProviderState(discovery.Resources),
            new PlanningContext(false, false, context.TransactionId), cancellationToken);
        var current = plan.SingleOrDefault(item => item.Id == action.Id);
        // PATH actions share a list. Other planned actions can legitimately alter index/count.
        var properties = action.CurrentProperties.Where(pair =>
            action.Resource.ResourceType != EnvironmentProfileMapper.PathResourceType
            || pair.Key is not ("index" or "count")).ToArray();
        if (current is null || current.Operation != action.Operation
            || properties.Any(pair => !current.CurrentProperties.TryGetValue(pair.Key, out var value)
                || value != pair.Value))
            throw new InvalidOperationException($"Ресурс {action.Resource.Identity} изменился после построения плана; создайте новый план.");
    }
}

public sealed class UnifiedApplyWorkflow
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private readonly WinStateOptions _options;
    private readonly ProfileEngine _profileEngine;
    private readonly ProfileValidator _validator;
    private readonly WindowsSystemProfileLoader _systemProfileLoader;
    private readonly EnvironmentStateProvider _environmentProvider;
    private readonly WingetPackageProvider _wingetProvider;
    private readonly WindowsFeatureProvider _featureProvider;
    private readonly WindowsSystemProvider _systemProvider;
    private readonly WindowsSettingsProvider _settingsProvider;
    private readonly ApplyEngine _engine;
    private readonly WorkspaceControlWorkflow _workspace;
    private readonly TransactionHistoryStore _history;

    public UnifiedApplyWorkflow(
        WinStateOptions options,
        ProfileEngine profileEngine,
        ProfileValidator validator,
        WindowsSystemProfileLoader systemProfileLoader,
        EnvironmentStateProvider environmentProvider,
        WingetPackageProvider wingetProvider,
        WindowsFeatureProvider featureProvider,
        WindowsSystemProvider systemProvider,
        WindowsSettingsProvider settingsProvider,
        ApplyEngine engine,
        TransactionHistoryStore history, WorkspaceControlWorkflow workspace)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _profileEngine = profileEngine ?? throw new ArgumentNullException(nameof(profileEngine));
        _validator = validator ?? throw new ArgumentNullException(nameof(validator));
        _systemProfileLoader = systemProfileLoader ?? throw new ArgumentNullException(nameof(systemProfileLoader));
        _environmentProvider = environmentProvider ?? throw new ArgumentNullException(nameof(environmentProvider));
        _wingetProvider = wingetProvider ?? throw new ArgumentNullException(nameof(wingetProvider));
        _featureProvider = featureProvider ?? throw new ArgumentNullException(nameof(featureProvider));
        _systemProvider = systemProvider ?? throw new ArgumentNullException(nameof(systemProvider));
        _settingsProvider = settingsProvider ?? throw new ArgumentNullException(nameof(settingsProvider));
        _engine = engine ?? throw new ArgumentNullException(nameof(engine));
        _history = history ?? throw new ArgumentNullException(nameof(history));
        _workspace = workspace ?? throw new ArgumentNullException(nameof(workspace));
    }

    public IReadOnlyCollection<string> RegisteredProviders => _engine.RegisteredProviders;

    public Task<UnifiedApplyPlanReport> PlanAsync(
        string profilePath, IReadOnlyDictionary<string, string>? variables,
        IReadOnlyDictionary<string, string?> environment, CancellationToken cancellationToken)
        => PlanCoreAsync(profilePath, variables, environment, false, cancellationToken);

    internal Task<UnifiedApplyPlanReport> ObserveAsync(string profilePath, IReadOnlyDictionary<string, string>? variables,
        IReadOnlyDictionary<string, string?> environment, CancellationToken cancellationToken)
        => PlanCoreAsync(profilePath, variables, environment, true, cancellationToken);

    private async Task<UnifiedApplyPlanReport> PlanCoreAsync(
        string profilePath,
        IReadOnlyDictionary<string, string>? variables,
        IReadOnlyDictionary<string, string?> environment,
        bool observe, CancellationToken cancellationToken)
    {
        var loaded = await _profileEngine.LoadAsync(
            profilePath,
            new ProfileLoadOptions(variables, environment),
            cancellationToken);
        var validation = _validator.Validate(loaded.Profile);
        if (!validation.IsValid)
        {
            return new UnifiedApplyPlanReport(
                loaded,
                validation,
                _engine.BuildPlan(loaded.Profile.Metadata.Name, Array.Empty<PlannedAction>()),
                Array.Empty<ProviderDiagnostic>(),
                true);
        }

        var systemProfile = _systemProfileLoader.Load(loaded);
        var settings = WindowsSettingsProfile.Load(loaded);
        var actions = new List<PlannedAction>();
        List<ResourceObservation>? observations = observe ? [] : null;
        var diagnostics = new List<ProviderDiagnostic>();
        var supported = true;
        var workingDirectory = Path.GetDirectoryName(Path.GetFullPath(profilePath))
            ?? Environment.CurrentDirectory;
        var providerContext = new ProviderContext(
            loaded.Profile.Metadata.Name,
            false,
            workingDirectory);
        var planningContext = new PlanningContext(
            loaded.Profile.Settings.StrictMode,
            false,
            loaded.Profile.Metadata.Name);

        if (UsesEnvironment(loaded.Profile))
        {
            supported &= await AppendPlanAsync(
                _environmentProvider,
                EnvironmentProfileMapper.CreateDesiredState(loaded.Profile),
                "Environment Provider доступен только в Windows.",
                providerContext,
                planningContext,
                actions,
                diagnostics, observations,
                cancellationToken);
        }

        if (loaded.Profile.Packages.Count > 0)
        {
            supported &= await AppendPlanAsync(
                _wingetProvider,
                WingetProfileMapper.CreateDesiredState(loaded.Profile),
                "WinGet Provider недоступен. Проверьте Windows App Installer.",
                providerContext,
                planningContext,
                actions,
                diagnostics, observations,
                cancellationToken);
        }

        if (loaded.Profile.Features.Count > 0)
        {
            supported &= await AppendPlanAsync(
                _featureProvider,
                WindowsFeatureProfileMapper.CreateDesiredState(loaded.Profile),
                "Windows Features Provider доступен только в Windows.",
                providerContext,
                planningContext,
                actions,
                diagnostics, observations,
                cancellationToken);
        }

        if (systemProfile.HasResources)
        {
            supported &= await AppendPlanAsync(
                _systemProvider,
                WindowsSystemProfileMapper.CreateDesiredState(systemProfile),
                "Windows System Control доступен только в Windows.",
                providerContext,
                planningContext,
                actions,
                diagnostics, observations,
                cancellationToken);
        }

        if (settings.Resources.Count > 0)
        {
            supported &= await AppendPlanAsync(_settingsProvider, settings,
                "Windows Settings доступен только в Windows.", providerContext, planningContext,
                actions, diagnostics, observations, cancellationToken);
        }

        if (loaded.Workspace is { HasResources: true })
        {
            try
            {
                var workspace = await _workspace.PlanProfileAsync(loaded, cancellationToken);
                var blocked = workspace.Report.Actions.Where(action => action.Blocked).ToArray();
                supported &= workspace.Report.IsSupported && workspace.Report.IsValid && blocked.Length == 0;
                diagnostics.AddRange(workspace.Report.Diagnostics.Select(message =>
                    new ProviderDiagnostic("workspace.diagnostic", message, false)));
                diagnostics.AddRange(blocked.Select(action =>
                    new ProviderDiagnostic("workspace.blocked", action.Explanation, false)));
                actions.AddRange(workspace.Actions);
                if (observations is not null) observations.AddRange(_workspace.ObserveResources(loaded, workspace.Report));
            }
            catch (Exception exception) when (observe && IsObservationFailure(exception))
            {
                supported = false;
                diagnostics.Add(new ProviderDiagnostic("workspace.observation.failed", "Не удалось прочитать состояние Workspace."));
                observations!.AddRange(_workspace.ObserveResources(loaded, null));
            }
        }

        return new UnifiedApplyPlanReport(
            loaded,
            validation,
            _engine.BuildPlan(loaded.Profile.Metadata.Name, actions),
            diagnostics,
            supported) { Observations = observations?.OrderBy(item => item.Id, StringComparer.Ordinal).ToArray() ?? [] };
    }

    public async Task<ApplyEngineReport> ApplyAsync(
        string profilePath,
        IReadOnlyDictionary<string, string>? variables,
        IReadOnlyDictionary<string, string?> environment,
        ApplyEngineOptions options,
        bool isElevated,
        CancellationToken cancellationToken)
    {
        var plan = await PlanAsync(profilePath, variables, environment, cancellationToken);
        return await ExecutePlanAsync(profilePath, plan, options, isElevated, cancellationToken);
    }

    public async Task<ApplyEngineReport> ApplyReviewedAsync(
        string profilePath,
        IReadOnlyDictionary<string, string>? variables,
        IReadOnlyDictionary<string, string?> environment,
        string reviewedFingerprint,
        ApplyEngineOptions options,
        bool isElevated,
        CancellationToken cancellationToken)
    {
        var plan = await PlanAsync(profilePath, variables, environment, cancellationToken);
        PlanReviewFingerprint.RequireMatch(reviewedFingerprint, PlanReviewFingerprint.ForProfile(plan));
        return await ExecutePlanAsync(profilePath, plan, options, isElevated, cancellationToken);
    }

    private async Task<ApplyEngineReport> ExecutePlanAsync(
        string profilePath,
        UnifiedApplyPlanReport plan,
        ApplyEngineOptions options,
        bool isElevated,
        CancellationToken cancellationToken)
    {
        if (!plan.Validation.IsValid)
        {
            throw new InvalidDataException("Профиль содержит ошибки и не может быть применён.");
        }

        if (!plan.IsSupported)
        {
            throw new PlatformNotSupportedException(
                "Один или несколько providers текущего профиля недоступны.");
        }

        if (!options.AllowWorkspaceDelete && plan.Plan.OrderedActions.Any(action =>
            action.ProviderId == "workspace" && action.Operation == ActionType.Remove))
            throw new InvalidOperationException("Workspace удаления требуют --allow-delete.");
        if (!options.AllowWorkspaceModules && plan.Plan.OrderedActions.Any(action =>
            action.ProviderId == "workspace" && action.Resource.ResourceType == "powershell.modules"))
            throw new InvalidOperationException("Workspace установка модулей требует --allow-modules.");

        var report = await _engine.ExecuteAsync(
            new ApplyEngineRequest(
                plan.Loaded.Profile.Metadata.Name,
                Path.GetDirectoryName(Path.GetFullPath(profilePath)) ?? Environment.CurrentDirectory,
                Path.Combine(_options.HomeDirectory, "backups"),
                plan.Plan.OrderedActions,
                options,
                isElevated && ApplyEngine.IsAdministrator()),
            cancellationToken);
        await RecordHistoryAsync(report, "unified-apply", cancellationToken);
        return report;
    }

    public async Task<ApplyEngineReport> ResumeAsync(string manifestPath, CancellationToken cancellationToken)
    {
        RequireCurrentHome(manifestPath);
        var report = await _engine.ResumeAsync(manifestPath, cancellationToken);
        await RecordHistoryAsync(report, "resume", cancellationToken);
        return report;
    }

    public async Task<ApplyEngineReport> RollbackAsync(string manifestPath, CancellationToken cancellationToken)
    {
        RequireCurrentHome(manifestPath);
        var report = await _engine.RollbackAsync(manifestPath, cancellationToken);
        await RecordHistoryAsync(report, "unified-rollback", cancellationToken);
        return report;
    }

    private void RequireCurrentHome(string manifestPath)
    {
        var root = TransactionSafety.RootForManifest(manifestPath);
        if (!Path.GetFullPath(Path.Combine(_options.HomeDirectory, "backups")).Equals(root,
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            throw new InvalidDataException("Журнал не принадлежит текущему home.");
    }

    public Task<IReadOnlyList<ApplyTransactionManifest>> ListTransactionsAsync(CancellationToken cancellationToken)
        => _engine.ListTransactionsAsync(Path.Combine(_options.HomeDirectory, "backups"), cancellationToken);

    public Task<ApplyTransactionManifest> InspectAsync(string id, CancellationToken cancellationToken)
        => _engine.InspectAsync(TransactionPath(id), cancellationToken);

    public Task<ApplyTransactionManifest> RecoverAsync(string id, CancellationToken cancellationToken)
        => _engine.RecoverAsync(TransactionPath(id), cancellationToken);

    public Task<ApplyTransactionManifest> AcknowledgeAsync(string id, CancellationToken cancellationToken)
        => _engine.AcknowledgeAsync(TransactionPath(id), cancellationToken);

    public string TransactionPath(string id)
    {
        if (string.IsNullOrWhiteSpace(id) || !id.StartsWith("txn-", StringComparison.Ordinal)
            || id.Any(character => !char.IsAsciiLetterOrDigit(character) && character != '-'))
            throw new ArgumentException("Некорректный transaction id.");
        return Path.Combine(_options.HomeDirectory, "backups", "transactions", id, "transaction.json");
    }

    public async Task<UnifiedApplyStatusReport> GetStatusAsync(CancellationToken cancellationToken)
    {
        var transactions = await _engine.ListTransactionsAsync(
            Path.Combine(_options.HomeDirectory, "backups"),
            cancellationToken);
        var resumable = transactions.Count(ApplyEngine.CanResume);
        var rebootPending = transactions.Count(transaction =>
            transaction.Status == Domain.Transactions.TransactionStatus.SucceededRebootPending);
        return new UnifiedApplyStatusReport(
            _engine.RegisteredProviders,
            transactions.Count,
            resumable,
            rebootPending,
            transactions.Take(12).ToArray());
    }

    public async Task<SystemProvidersStatusReport> GetProvidersStatusAsync(
        CancellationToken cancellationToken)
    {
        var diagnostics = new List<ProviderDiagnostic>();
        var installed = 0;
        var updates = 0;
        var enabled = 0;
        var disabled = 0;
        if (_wingetProvider.IsSupported)
        {
            var discovery = await _wingetProvider.DiscoverAsync(
                new ProviderContext("status", false, Environment.CurrentDirectory),
                cancellationToken);
            installed = discovery.Resources.Count;
            updates = discovery.Resources.Count(resource =>
                resource.Properties.TryGetValue("availableVersion", out var value)
                && !string.IsNullOrWhiteSpace(value.Value));
            diagnostics.AddRange(discovery.Diagnostics);
        }

        if (_featureProvider.IsSupported)
        {
            var discovery = await _featureProvider.DiscoverAsync(
                new ProviderContext("status", false, Environment.CurrentDirectory),
                cancellationToken);
            enabled = discovery.Resources.Count(resource => resource.State == Domain.Configuration.DesiredState.Enabled);
            disabled = discovery.Resources.Count(resource => resource.State == Domain.Configuration.DesiredState.Disabled);
            diagnostics.AddRange(discovery.Diagnostics);
        }

        if (!_systemProvider.IsSupported)
        {
            diagnostics.Add(new ProviderDiagnostic(
                "windows.system.unsupported",
                "Registry, Services, Startup и Scheduled Tasks доступны только в Windows.",
                true));
        }

        return new SystemProvidersStatusReport(
            _environmentProvider.IsSupported,
            _wingetProvider.IsSupported,
            _featureProvider.IsSupported,
            installed,
            updates,
            enabled,
            disabled,
            diagnostics);
    }

    private static async Task<bool> AppendPlanAsync(
        IStateProvider provider,
        DesiredProviderState desiredState,
        string unsupportedMessage,
        ProviderContext providerContext,
        PlanningContext planningContext,
        ICollection<PlannedAction> actions,
        ICollection<ProviderDiagnostic> diagnostics, ICollection<ResourceObservation>? observations,
        CancellationToken cancellationToken)
    {
        var supported = provider switch
        {
            EnvironmentStateProvider environment => environment.IsSupported,
            WingetPackageProvider winget => winget.IsSupported,
            WindowsFeatureProvider features => features.IsSupported,
            WindowsSystemProvider system => system.IsSupported,
            WindowsSettingsProvider settings => settings.IsSupported,
            _ => true
        };
        if (!supported)
        {
            diagnostics.Add(new ProviderDiagnostic($"{provider.Id}.unsupported", unsupportedMessage, true));
            ResourceObservation.Append(observations, desiredState.Resources, null);
            return false;
        }

        try
        {
            var discovery = await provider.DiscoverAsync(providerContext, cancellationToken);
            diagnostics.AddRange(discovery.Diagnostics);
            // Ошибка discovery не означает отсутствие ресурсов.
            if (discovery.Diagnostics.Any(diagnostic => !diagnostic.IsWarning ||
                diagnostic.Code.Contains("failed", StringComparison.OrdinalIgnoreCase)))
            {
                ResourceObservation.Append(observations, desiredState.Resources, null);
                return false;
            }
            var current = new CurrentProviderState(discovery.Resources);
            // Целевые Windows-провайдеры читают каждый ресурс отдельно. Ошибка одной задачи/метрики
            // не должна превращать уже доступные соседние ресурсы в неизвестные.
            if (observations is not null && provider is (WindowsSystemProvider or WindowsSettingsProvider))
            {
                var complete = true;
                foreach (var resource in desiredState.Resources)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    try
                    {
                        var result = await provider.PlanAsync(new DesiredProviderState([resource]), current, planningContext, cancellationToken);
                        ResourceObservation.Append(observations, [resource], result);
                        foreach (var action in result) actions.Add(action);
                        complete &= !result.Any(action => action.Operation is ActionType.Manual or ActionType.Unsupported);
                    }
                    catch (Exception exception) when (IsObservationFailure(exception))
                    {
                        diagnostics.Add(ObservationDiagnostic(provider.Id, exception));
                        ResourceObservation.Append(observations, [resource], null);
                        complete = false;
                    }
                }
                return complete;
            }
            var planned = await provider.PlanAsync(desiredState, current, planningContext, cancellationToken);
            ResourceObservation.Append(observations, desiredState.Resources, planned);
            foreach (var action in planned) actions.Add(action);
            return !planned.Any(action => action.Operation is ActionType.Unsupported or ActionType.Manual);
        }
        catch (Exception exception) when (observations is not null && IsObservationFailure(exception))
        {
            diagnostics.Add(ObservationDiagnostic(provider.Id, exception));
            ResourceObservation.Append(observations, desiredState.Resources, null);
            return false;
        }
    }

    private static bool IsObservationFailure(Exception exception) => exception is IOException or UnauthorizedAccessException or
        InvalidDataException or InvalidOperationException or PlatformNotSupportedException or JsonException or
        System.ComponentModel.Win32Exception or ProcessTerminationException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException;

    private static ProviderDiagnostic ObservationDiagnostic(string provider, Exception exception)
    {
        var root = exception.GetBaseException();
        return new ProviderDiagnostic(provider + ".observation.failed",
            $"Ошибка чтения ({root.GetType().Name}, HRESULT 0x{(uint)root.HResult:x8}).");
    }

    private static bool UsesEnvironment(Domain.Profiles.WinStateProfile profile)
        => profile.Environment.User.Count > 0
            || profile.Environment.Machine.Count > 0
            || profile.Environment.UserPath.Count > 0
            || profile.Environment.MachinePath.Count > 0;

    private Task RecordHistoryAsync(
        ApplyEngineReport report,
        string mode,
        CancellationToken cancellationToken)
    {
        if (report.TransactionId == "no-op")
        {
            return Task.CompletedTask;
        }

        var actions = report.Results.Select(result => new StoredTransactionAction(
            result.ActionId,
            result.ProviderId,
            result.Status.ToString(),
            JsonSerializer.Serialize(new
            {
                result.Message,
                result.StartedAt,
                result.CompletedAt
            }, JsonOptions),
            result.BackupReference)).ToArray();
        return _history.RecordAsync(
            new StoredTransaction(
                report.TransactionId,
                report.ProfileId,
                report.StartedAt,
                report.CompletedAt,
                report.Status.ToString(),
                mode,
                report.RebootRequired,
                actions),
            cancellationToken);
    }
}