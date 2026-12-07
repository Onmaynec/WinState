using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using WinState.Apply;
using WinState.Core.Profiles;
using WinState.Domain.Configuration;
using WinState.Domain.Planning;
using WinState.Domain.Providers;
using WinState.Domain.Resources;
using WinState.Domain.Security;

namespace WinState.App;

/// <summary>
/// Управляет пользовательским workspace: Git config, PowerShell modules,
/// файлами и каталогами. Удаление разрешено только для owned resources.
/// </summary>
public sealed class WorkspaceControlWorkflow
{
    private const int ManifestSchemaVersion = 1;
    private const int OwnershipSchemaVersion = 1;
    private const int TransactionSchemaVersion = 1;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly string _homeDirectory;
    private readonly string _ownershipPath;
    private readonly IGitConfigurationClient _git;
    private readonly IPowerShellModuleClient _modules;

    public WorkspaceControlWorkflow(
        string homeDirectory,
        IGitConfigurationClient? git = null,
        IPowerShellModuleClient? modules = null)
    {
        _homeDirectory = Path.GetFullPath(homeDirectory ?? throw new ArgumentNullException(nameof(homeDirectory)));
        _ownershipPath = Path.Combine(_homeDirectory, "ownership", "workspace.json");
        _git = git ?? new ProcessGitConfigurationClient();
        _modules = modules ?? new ProcessPowerShellModuleClient();
    }

    public async Task<WorkspaceValidationReport> ValidateAsync(
        string manifestPath,
        CancellationToken cancellationToken, ProfileLoadOptions? profileOptions = null)
    {
        var loaded = await LoadManifestAsync(manifestPath, cancellationToken, profileOptions);
        var issues = ValidateManifest(loaded.Manifest, loaded.FullPath);
        return new WorkspaceValidationReport(
            loaded.FullPath,
            loaded.Manifest.Name,
            issues.Count == 0,
            issues);
    }

    public async Task<WorkspacePlanReport> PlanAsync(
        string manifestPath,
        string? reportDirectory,
        CancellationToken cancellationToken, ProfileLoadOptions? profileOptions = null)
    {
        var loaded = await LoadManifestAsync(manifestPath, cancellationToken, profileOptions);
        return await PlanLoadedAsync(loaded, reportDirectory, cancellationToken);
    }

    private async Task<WorkspacePlanReport> PlanLoadedAsync(
        LoadedWorkspaceManifest loaded, string? reportDirectory, CancellationToken cancellationToken, bool writeReports = true)
    {
        var issues = ValidateManifest(loaded.Manifest, loaded.FullPath);
        var diagnostics = new List<string>(issues);
        var ownership = await LoadOwnershipAsync(cancellationToken);
        var actions = new List<WorkspaceAction>();
        var supported = true;

        if (loaded.Manifest.Git.Count > 0 && !_git.IsSupported)
        {
            supported = false;
            diagnostics.Add("git executable не найден; Git configuration provider недоступен.");
        }

        if (loaded.Manifest.PowerShellModules.Count > 0 && !_modules.IsSupported)
        {
            supported = false;
            diagnostics.Add("PowerShell не найден; PowerShell modules provider недоступен.");
        }

        if (issues.Count == 0)
        {
            await PlanGitAsync(loaded.Manifest, ownership, actions, cancellationToken);
            await PlanModulesAsync(loaded.Manifest, actions, cancellationToken);
            PlanDirectories(loaded, ownership, actions, cancellationToken);
            await PlanFilesAsync(loaded, ownership, actions, cancellationToken);
        }

        var plan = new WorkspacePlanReport(
            loaded.FullPath,
            loaded.Manifest.Name,
            DateTimeOffset.UtcNow,
            issues.Count == 0,
            supported,
            actions.Count,
            actions.Count(action => action.Destructive),
            actions.Count(action => !action.SupportsRollback),
            actions,
            diagnostics,
            null,
            null);
        return writeReports ? await WritePlanReportsAsync(plan, reportDirectory, cancellationToken) : plan;
    }

    public async Task<WorkspaceReviewReport> ReviewAsync(
        string manifestPath, string? reportDirectory, CancellationToken cancellationToken,
        ProfileLoadOptions? profileOptions = null)
    {
        var loaded = await LoadManifestAsync(manifestPath, cancellationToken, profileOptions);
        var plan = await PlanLoadedAsync(loaded, reportDirectory, cancellationToken);
        if (!plan.IsValid || !plan.IsSupported || plan.Actions.Any(action => action.Blocked))
            return new WorkspaceReviewReport(plan, null);
        var actions = await BuildActionsAsync(loaded, plan, cancellationToken);
        return new WorkspaceReviewReport(plan, PlanReviewFingerprint.ForWorkspace(loaded.FullPath, plan.Name, actions));
    }

    public Task<WorkspaceExecutionReport> ApplyAsync(
        string manifestPath,
        bool allowPowerShellModules,
        bool allowDelete,
        string? reportDirectory,
        CancellationToken cancellationToken, ProfileLoadOptions? profileOptions = null)
        => ApplyCoreAsync(manifestPath, allowPowerShellModules, allowDelete, reportDirectory,
            cancellationToken, profileOptions, null);

    public Task<WorkspaceExecutionReport> ApplyReviewedAsync(
        string manifestPath, string reviewedFingerprint, bool allowPowerShellModules,
        bool allowDelete, string? reportDirectory, CancellationToken cancellationToken,
        ProfileLoadOptions? profileOptions = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reviewedFingerprint);
        return ApplyCoreAsync(manifestPath, allowPowerShellModules, allowDelete, reportDirectory,
            cancellationToken, profileOptions, reviewedFingerprint);
    }

    private async Task<WorkspaceExecutionReport> ApplyCoreAsync(
        string manifestPath, bool allowPowerShellModules, bool allowDelete, string? reportDirectory,
        CancellationToken cancellationToken, ProfileLoadOptions? profileOptions, string? reviewedFingerprint)
    {
        var loaded = await LoadManifestAsync(manifestPath, cancellationToken, profileOptions);
        var plan = await PlanLoadedAsync(loaded, reportDirectory, cancellationToken);
        EnsurePlanAllowed(plan, allowPowerShellModules, allowDelete);
        var actions = await BuildActionsAsync(loaded, plan, cancellationToken);
        if (reviewedFingerprint is not null)
            PlanReviewFingerprint.RequireMatch(reviewedFingerprint,
                PlanReviewFingerprint.ForWorkspace(loaded.FullPath, plan.Name, actions));

        var execution = await CreateEngine().ExecuteAsync(new ApplyEngineRequest(
            plan.Name, loaded.Directory, Path.Combine(_homeDirectory, "backups"), actions,
            new ApplyEngineOptions { AllowIrreversible = allowPowerShellModules }), cancellationToken);
        var report = new WorkspaceExecutionReport(execution.TransactionId, loaded.FullPath, plan.Name,
            execution.StartedAt, execution.CompletedAt, execution.Succeeded, execution.RolledBack,
            execution.Results.Count(item => item.Status == ActionStatus.Succeeded),
            execution.Succeeded ? 0 : Math.Max(1, execution.Results
                .Where(item => item.Status is ActionStatus.Failed or ActionStatus.VerificationFailed or ActionStatus.RollbackFailed)
                .Select(item => item.ActionId).Distinct().Count()),
            execution.ManifestPath, null, null,
            execution.Results.Select(item => $"[{item.Status}] {item.ActionId}: {item.Message}")
                .Append(execution.Message).ToArray());
        return await WriteExecutionReportsAsync(report, reportDirectory, CancellationToken.None);
    }

    internal async Task<(WorkspacePlanReport Report, IReadOnlyList<PlannedAction> Actions)> PlanProfileAsync(
        LoadedProfile profile, CancellationToken cancellationToken)
    {
        var loaded = FromProfile(profile);
        var plan = await PlanLoadedAsync(loaded, null, cancellationToken, writeReports: false);
        return (plan, plan.IsValid && plan.IsSupported && !plan.Actions.Any(action => action.Blocked)
            ? await BuildActionsAsync(loaded, plan, cancellationToken) : Array.Empty<PlannedAction>());
    }

    internal IReadOnlyList<ResourceObservation> ObserveResources(LoadedProfile profile, WorkspacePlanReport? plan)
    {
        var loaded = FromProfile(profile);
        var resources = loaded.Manifest.Git.Select(item => (Kind: "git", Type: "git.config", Name: item.Key))
            .Concat(loaded.Manifest.PowerShellModules.Select(item => (Kind: "module", Type: "powershell.modules", Name: item.Name)))
            .Concat(loaded.Manifest.Directories.Select(item => (Kind: "directory", Type: "files.managed", Name: ResolveManagedPath(item.Path, loaded.Directory))))
            .Concat(loaded.Manifest.Files.Select(item => (Kind: "file", Type: "files.managed", Name: ResolveManagedPath(item.Path, loaded.Directory))));
        var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var actions = (plan?.Actions ?? []).GroupBy(action => action.Provider + "\n" + action.Resource, comparer)
            .ToDictionary(group => group.Key, group => group.First(), comparer);
        return resources.Select(item =>
        {
            var identity = OwnershipKey(item.Kind, item.Name);
            var resource = new StateResource { ProviderId = WorkspaceExecutor.Id, ResourceType = item.Type,
                Identity = identity, State = DesiredState.Configured,
                Properties = new Dictionary<string, StateValue> { ["name"] = StateValue.From(item.Name) } };
            if (plan is not { IsValid: true } || item.Kind == "git" && !_git.IsSupported || item.Kind == "module" && !_modules.IsSupported)
                return ResourceObservation.Create(resource, ResourceObservation.Unknown);
            if (!actions.TryGetValue(item.Type + "\n" + item.Name, out var action)) return ResourceObservation.Create(resource, ResourceObservation.Matched);
            return ResourceObservation.Create(resource, action.Blocked ? ResourceObservation.Blocked : ResourceObservation.Drift,
                action.Operation, action.Risk);
        }).ToArray();
    }

    private static async Task<IReadOnlyList<PlannedAction>> BuildActionsAsync(
        LoadedWorkspaceManifest loaded, WorkspacePlanReport plan, CancellationToken cancellationToken)
    {
        var actions = new List<PlannedAction>();
        foreach (var action in plan.Actions)
        {
            byte[]? bytes = null;
            WorkspacePowerShellModule? module = null;
            if (action.Provider == "powershell.modules")
                module = loaded.Manifest.PowerShellModules.Single(item =>
                    item.Name.Equals(action.Resource, StringComparison.OrdinalIgnoreCase));
            else if (action.Provider == "files.managed" && !action.Destructive
                && !action.Operation.Contains("каталог", StringComparison.OrdinalIgnoreCase))
            {
                var file = loaded.Manifest.Files.Single(item =>
                    PathEquals(ResolveManagedPath(item.Path, loaded.Directory), action.Resource));
                bytes = await ResolveDesiredFileBytesAsync(file, loaded.Directory, cancellationToken);
                if (!string.Equals(Sha256(bytes), action.Desired, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Исходный файл изменился после построения плана.");
            }
            var payload = new WorkspacePayload(action, bytes, module);
            actions.Add(new PlannedAction
            {
                Id = action.Id,
                ProviderId = WorkspaceExecutor.Id,
                Resource = new StateResource
                {
                    ProviderId = WorkspaceExecutor.Id,
                    ResourceType = action.Provider,
                    Identity = OwnershipKeyForAction(action),
                    State = action.Destructive ? DesiredState.Absent : DesiredState.Present,
                    Properties = new Dictionary<string, StateValue>
                    {
                        ["payload"] = StateValue.From(JsonSerializer.Serialize(payload, JsonOptions))
                    }
                },
                Operation = action.Destructive ? ActionType.Remove : ActionType.Modify,
                Risk = action.Destructive ? RiskLevel.High : action.Risk == "Низкий" ? RiskLevel.Low : RiskLevel.Medium,
                SupportsRollback = action.SupportsRollback,
                DependsOn = actions.Count == 0 ? Array.Empty<string>() : [actions[^1].Id],
                Explanation = action.Explanation
            });
        }

        return actions;
    }

    internal IApplyProviderExecutor CreateExecutor() => new WorkspaceExecutor(this);

    private ApplyEngine CreateEngine() => new([CreateExecutor()]);

    private sealed record WorkspacePayload(WorkspaceAction Action, byte[]? Bytes, WorkspacePowerShellModule? Module);

    private sealed class WorkspaceExecutor(WorkspaceControlWorkflow owner) : IApplyProviderExecutor
    {
        public const string Id = "workspace";
        public string ProviderId => Id;
        public bool IsSupported => true;

        private static WorkspacePayload Decode(PlannedAction action)
            => JsonSerializer.Deserialize<WorkspacePayload>(action.Resource.Properties["payload"].Value!, JsonOptions)
                ?? throw new InvalidDataException("Workspace action payload повреждён.");

        private static string CheckpointPath(PlannedAction action, ProviderExecutionContext context)
            => Path.Combine(context.BackupDirectory, action.Id + ".json");

        public async Task ValidateBeforeApplyAsync(PlannedAction action, ProviderExecutionContext context,
            CancellationToken cancellationToken)
        {
            var payload = Decode(action);
            var workspace = payload.Action;
            var ownership = await owner.LoadOwnershipAsync(cancellationToken);
            await owner.ValidateActionAsync(workspace, payload.Bytes, ownership, cancellationToken);
        }

        public async Task<RollbackPreparationResult> PrepareRollbackAsync(PlannedAction action,
            ProviderExecutionContext context, CancellationToken cancellationToken)
        {
            var payload = Decode(action);
            var workspace = payload.Action;
            var ownership = await owner.LoadOwnershipAsync(cancellationToken);
            var entry = new WorkspaceTransactionEntry
            {
                ActionId = workspace.Id,
                Provider = workspace.Provider,
                Operation = workspace.Operation,
                Resource = workspace.Resource,
                SupportsRollback = workspace.SupportsRollback,
                WasOwned = Owns(ownership, OwnershipKeyForAction(workspace)),
                DesiredValue = workspace.Desired
            };
            await owner.PrepareActionAsync(workspace, payload.Bytes, entry, context.BackupDirectory, ownership, cancellationToken);
            var path = CheckpointPath(action, context);
            await WriteJsonAtomicallyAsync(path, entry, cancellationToken);
            return new RollbackPreparationResult(true, path, "Workspace checkpoint создан.");
        }

        public async Task ValidateCheckpointAsync(PlannedAction action, string backupReference,
            CancellationToken cancellationToken)
        {
            var entry = JsonSerializer.Deserialize<WorkspaceTransactionEntry>(
                await File.ReadAllTextAsync(backupReference, cancellationToken), JsonOptions)
                ?? throw new InvalidDataException("Workspace checkpoint повреждён.");
            if (entry.BackupPath is null)
                return;
            var relative = Path.GetRelativePath(Path.GetDirectoryName(backupReference)!, entry.BackupPath);
            if (Path.IsPathRooted(relative) || relative == ".." ||
                relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                throw new InvalidDataException("Workspace backup находится за пределами checkpoint.");
            if (string.IsNullOrWhiteSpace(entry.BackupSha256) || !string.Equals(entry.BackupSha256,
                await TransactionSafety.HashAsync(entry.BackupPath, cancellationToken), StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Контрольная сумма backup не совпадает.");
        }

        public async Task<ActionExecutionResult> ApplyAsync(PlannedAction action, ProviderExecutionContext context,
            CancellationToken cancellationToken)
        {
            var payload = Decode(action);
            var ownership = await owner.LoadOwnershipAsync(cancellationToken);
            await owner.ValidateActionAsync(payload.Action, payload.Bytes, ownership, cancellationToken);
            await owner.ApplyActionAsync(payload.Action, payload.Module, payload.Bytes, ownership, cancellationToken);
            await owner.VerifyActionAsync(payload.Action, payload.Module, cancellationToken);
            await owner.SaveOwnershipAsync(ownership, cancellationToken);
            return new ActionExecutionResult(ActionStatus.Succeeded, payload.Action.Explanation, []);
        }

        public async Task<VerificationResult> VerifyAsync(PlannedAction action, ProviderExecutionContext context,
            CancellationToken cancellationToken)
        {
            var payload = Decode(action);
            try
            {
                await owner.VerifyActionAsync(payload.Action, payload.Module, cancellationToken);
                var ownership = await owner.LoadOwnershipAsync(cancellationToken);
                var match = Owns(ownership, OwnershipKeyForAction(payload.Action)) != payload.Action.Destructive;
                return new VerificationResult(match, match ? "Workspace и ownership подтверждены." : "Ownership не подтверждён.");
            }
            catch (InvalidOperationException exception)
            {
                return new VerificationResult(false, exception.Message);
            }
        }

        public async Task<RollbackExecutionResult> RollbackAsync(RollbackAction action,
            ProviderExecutionContext context, CancellationToken cancellationToken)
        {
            var entry = JsonSerializer.Deserialize<WorkspaceTransactionEntry>(
                await File.ReadAllTextAsync(action.BackupReference, cancellationToken), JsonOptions)
                ?? throw new InvalidDataException("Workspace checkpoint повреждён.");
            var ownership = await owner.LoadOwnershipAsync(cancellationToken);
            // Не затираем стороннее изменение, произошедшее после apply или после прерванного rollback.
            var current = await owner.ReadCurrentAsync(entry.Provider, entry.Operation, entry.Resource, cancellationToken);
            var previous = entry.Provider == "files.managed" && entry.Operation.Contains("каталог", StringComparison.OrdinalIgnoreCase)
                ? entry.Existed ? "exists" : null
                : entry.Provider == "files.managed" ? entry.BackupSha256 : entry.PreviousValue;
            var desired = entry.DesiredValue == "directory" && entry.Provider == "files.managed"
                && entry.Operation.Contains("каталог", StringComparison.OrdinalIgnoreCase) ? "exists" : entry.DesiredValue;
            if (!string.Equals(current, previous, StringComparison.Ordinal) && !string.Equals(current, desired, StringComparison.Ordinal))
                return new RollbackExecutionResult(false, "Ресурс изменён вне транзакции; откат заблокирован.");
            await owner.RollbackEntryAsync(entry, ownership, cancellationToken);
            await owner.SaveOwnershipAsync(ownership, cancellationToken);
            return new RollbackExecutionResult(true, "Workspace ресурс и ownership восстановлены.");
        }
    }

    public async Task<WorkspaceRollbackReport> RollbackAsync(
        string transactionPath,
        CancellationToken cancellationToken)
    {
        var fullPath = Path.GetFullPath(transactionPath);
        var backupRoot = Path.Combine(_homeDirectory, "backups");
        var relative = Path.GetRelativePath(backupRoot, fullPath);
        if (Path.IsPathRooted(relative) || relative == ".." ||
            relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            throw new InvalidDataException("Checkpoint не принадлежит текущему home; укажите --home.");
        if (Path.GetFileName(Path.GetDirectoryName(Path.GetDirectoryName(fullPath))) == "transactions")
        {
            var engine = CreateEngine();
            var before = await engine.InspectAsync(fullPath, cancellationToken);
            if (before.Plan.Any(item => item.ProviderId != WorkspaceExecutor.Id))
                throw new InvalidDataException("Журнал не является транзакцией Workspace.");
            var report = await engine.RollbackAsync(fullPath, cancellationToken);
            var latest = report.Results.GroupBy(item => item.ActionId).Select(group => group.Last()).ToArray();
            return new WorkspaceRollbackReport(report.TransactionId, report.RolledBack,
                report.Results.Skip(before.Results.Count).Count(item => item.Status == ActionStatus.RolledBack),
                latest.Count(item => item.Status is ActionStatus.RollbackFailed or ActionStatus.Succeeded
                    or ActionStatus.Running or ActionStatus.Failed or ActionStatus.VerificationFailed or ActionStatus.RollbackRunning),
                report.Results.Skip(before.Results.Count).Select(item => item.Message).Append(report.Message).ToArray());
        }

        using var transactionLock = TransactionSafety.Acquire(backupRoot);
        // Не держим transaction.json открытым во время последующей атомарной замены.
        // Windows запрещает File.Move(overwrite) для открытого destination file.
        var json = await File.ReadAllTextAsync(fullPath, cancellationToken);
        RequireSchemaVersion(json, TransactionSchemaVersion, "Transaction manifest");
        var transaction = JsonSerializer.Deserialize<WorkspaceTransaction>(json, JsonOptions)
            ?? throw new InvalidDataException("Transaction manifest повреждён.");
        if (string.IsNullOrWhiteSpace(transaction.TransactionId) || transaction.Actions is null
            || transaction.Actions.Any(entry => entry is null
                || string.IsNullOrWhiteSpace(entry.Resource) || string.IsNullOrWhiteSpace(entry.ActionId)
                || entry.Provider is not ("git.config" or "powershell.modules" or "files.managed")
                || entry.Status is not ("pending" or "not-started" or "running" or "succeeded" or "failed" or "rolled-back" or "rollback-failed")))
            throw new InvalidDataException("Некорректный журнал Workspace.");
        if (transaction.Status is "rolled-back" or "failed-rolled-back")
            return new WorkspaceRollbackReport(transaction.TransactionId, true, 0, 0, []);
        await TransactionSafety.EnsureAllowedAsync(backupRoot, fullPath,
            transaction.StartedAt, cancellationToken);
        var ownership = await LoadOwnershipAsync(cancellationToken);
        var messages = new List<string>();
        cancellationToken.ThrowIfCancellationRequested();
        transaction.Status = "running";
        await SaveTransactionAsync(fullPath, transaction, CancellationToken.None);
        var (restored, skipped) = await RollbackEntriesAsync(fullPath, transaction, ownership, messages);
        transaction.Status = skipped == 0 ? "rolled-back" : "partially-rolled-back";
        transaction.CompletedAt = DateTimeOffset.UtcNow;
        await SaveTransactionAsync(fullPath, transaction, CancellationToken.None);
        return new WorkspaceRollbackReport(
            transaction.TransactionId,
            skipped == 0,
            restored,
            skipped,
            messages);
    }

    public async Task<WorkspaceStatusReport> GetStatusAsync(CancellationToken cancellationToken)
    {
        var ownership = await LoadOwnershipAsync(cancellationToken);
        var backupRoot = Path.Combine(_homeDirectory, "backups");
        var transactionRoot = Path.Combine(backupRoot, "workspace");
        var legacy = Directory.Exists(transactionRoot)
            ? Directory.EnumerateFiles(transactionRoot, "transaction.json", SearchOption.AllDirectories)
            : Enumerable.Empty<string>();
        var unified = await CreateEngine().ListTransactionsAsync(backupRoot, cancellationToken);
        var latest = legacy.Concat(unified.Where(item => item.Plan.Any(action => action.ProviderId == WorkspaceExecutor.Id))
            .Select(item => Path.Combine(backupRoot, "transactions", item.TransactionId, "transaction.json")))
            .Select(path => new FileInfo(path)).OrderByDescending(info => info.LastWriteTimeUtc).FirstOrDefault()?.FullName;
        return new WorkspaceStatusReport(
            _ownershipPath,
            ownership.Resources.Count(item => item.StartsWith("git:", StringComparison.OrdinalIgnoreCase)),
            ownership.Resources.Count(item => item.StartsWith("module:", StringComparison.OrdinalIgnoreCase)),
            ownership.Resources.Count(item => item.StartsWith("file:", StringComparison.OrdinalIgnoreCase)),
            ownership.Resources.Count(item => item.StartsWith("directory:", StringComparison.OrdinalIgnoreCase)),
            latest);
    }

    private static void EnsurePlanAllowed(
        WorkspacePlanReport plan,
        bool allowPowerShellModules,
        bool allowDelete)
    {
        if (!plan.IsValid)
        {
            throw new InvalidDataException("Workspace manifest не прошёл validation.");
        }

        if (!plan.IsSupported)
        {
            throw new PlatformNotSupportedException("Один или несколько Workspace providers недоступны.");
        }

        if (plan.Actions.Any(action => action.Blocked))
        {
            throw new InvalidOperationException("План содержит заблокированные действия.");
        }

        if (plan.DestructiveChanges > 0 && !allowDelete)
        {
            throw new InvalidOperationException("План содержит удаления. Добавьте --allow-delete.");
        }

        if (plan.Actions.Any(action => action.Provider == "powershell.modules") && !allowPowerShellModules)
        {
            throw new InvalidOperationException("Установка PowerShell modules требует --allow-modules.");
        }
    }

    private async Task PlanGitAsync(
        WorkspaceManifest manifest,
        OwnershipLedger ownership,
        ICollection<WorkspaceAction> actions,
        CancellationToken cancellationToken)
    {
        if (!_git.IsSupported)
        {
            return;
        }

        foreach (var entry in manifest.Git)
        {
            var current = await _git.ReadGlobalAsync(entry.Key, cancellationToken);
            if (IsAbsent(entry.State))
            {
                if (current is null)
                {
                    continue;
                }

                var owned = Owns(ownership, OwnershipKey("git", entry.Key));
                actions.Add(CreateAction(
                    "git.config",
                    owned ? "Удалить" : "Заблокировано",
                    entry.Key,
                    "Средний",
                    destructive: true,
                    supportsRollback: true,
                    blocked: !owned,
                    current,
                    desired: null,
                    owned
                        ? $"Удалить принадлежащую WinState настройку Git '{entry.Key}'."
                        : $"Настройка Git '{entry.Key}' не принадлежит WinState."));
            }
            else if (!string.Equals(current, entry.Value, StringComparison.Ordinal))
            {
                actions.Add(CreateAction(
                    "git.config",
                    "Установить",
                    entry.Key,
                    "Низкий",
                    destructive: false,
                    supportsRollback: true,
                    blocked: false,
                    current,
                    entry.Value,
                    $"Установить глобальную настройку Git '{entry.Key}'."));
            }
        }
    }

    private async Task PlanModulesAsync(
        WorkspaceManifest manifest,
        ICollection<WorkspaceAction> actions,
        CancellationToken cancellationToken)
    {
        if (!_modules.IsSupported)
        {
            return;
        }

        foreach (var module in manifest.PowerShellModules)
        {
            var current = await _modules.ReadInstalledVersionAsync(module.Name, cancellationToken);
            if (IsAbsent(module.State))
            {
                if (current is not null)
                {
                    actions.Add(CreateAction(
                        "powershell.modules",
                        "Заблокировано",
                        module.Name,
                        "Высокий",
                        destructive: true,
                        supportsRollback: false,
                        blocked: true,
                        current,
                        desired: null,
                        "WinState 1.0 не удаляет PowerShell modules автоматически."));
                }
            }
            else if (!VersionSatisfies(current, module.MinimumVersion))
            {
                actions.Add(CreateAction(
                    "powershell.modules",
                    "Установить",
                    module.Name,
                    "Средний",
                    destructive: false,
                    supportsRollback: false,
                    blocked: false,
                    current,
                    module.MinimumVersion ?? "latest",
                    $"Установить PowerShell module '{module.Name}' для CurrentUser."));
            }
        }
    }

    private static FileAttributes? ReadAttributes(string path)
    {
        SafePaths.RejectLinks(path);
        try { return File.GetAttributes(path); }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    private static void PlanDirectories(
        LoadedWorkspaceManifest loaded,
        OwnershipLedger ownership,
        ICollection<WorkspaceAction> actions,
        CancellationToken cancellationToken)
    {
        foreach (var directory in loaded.Manifest.Directories)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var path = ResolveManagedPath(directory.Path, loaded.Directory);
            var attributes = ReadAttributes(path);
            if (attributes is { } actual && (actual & FileAttributes.Directory) == 0)
            {
                actions.Add(CreateAction("files.managed", "Заблокировано", path, "Высокий", false, false, true,
                    "file", "directory", "Путь каталога занят файлом."));
                continue;
            }
            var exists = attributes is not null;
            if (IsAbsent(directory.State))
            {
                if (!exists)
                {
                    continue;
                }

                var owned = Owns(ownership, OwnershipKey("directory", path));
                var empty = !Directory.EnumerateFileSystemEntries(path).Any();
                var blocked = !owned || !empty;
                actions.Add(CreateAction(
                    "files.managed",
                    blocked ? "Заблокировано" : "Удалить каталог",
                    path,
                    "Высокий",
                    destructive: true,
                    supportsRollback: true,
                    blocked,
                    current: "exists",
                    desired: null,
                    !owned
                        ? "Каталог не принадлежит WinState."
                        : !empty
                            ? "WinState удаляет только пустые каталоги."
                            : "Удалить пустой управляемый каталог."));
            }
            else if (!exists)
            {
                actions.Add(CreateAction(
                    "files.managed",
                    "Создать каталог",
                    path,
                    "Низкий",
                    destructive: false,
                    supportsRollback: true,
                    blocked: false,
                    current: null,
                    desired: "directory",
                    "Создать управляемый каталог."));
            }
        }
    }

    private static async Task PlanFilesAsync(
        LoadedWorkspaceManifest loaded,
        OwnershipLedger ownership,
        ICollection<WorkspaceAction> actions,
        CancellationToken cancellationToken)
    {
        foreach (var file in loaded.Manifest.Files)
        {
            var path = ResolveManagedPath(file.Path, loaded.Directory);
            var attributes = ReadAttributes(path);
            if (attributes is { } actual && (actual & FileAttributes.Directory) != 0)
            {
                actions.Add(CreateAction("files.managed", "Заблокировано", path, "Высокий", false, false, true,
                    "directory", "file", "Путь файла занят каталогом."));
                continue;
            }
            var exists = attributes is not null;
            if (IsAbsent(file.State))
            {
                if (!exists)
                {
                    continue;
                }

                var owned = Owns(ownership, OwnershipKey("file", path));
                actions.Add(CreateAction(
                    "files.managed",
                    owned ? "Удалить файл" : "Заблокировано",
                    path,
                    "Высокий",
                    destructive: true,
                    supportsRollback: true,
                    blocked: !owned,
                    current: await FileSha256Async(path, cancellationToken),
                    desired: null,
                    owned
                        ? "Удалить управляемый файл после backup."
                        : "Файл не принадлежит WinState."));
                continue;
            }

            var desiredBytes = await ResolveDesiredFileBytesAsync(file, loaded.Directory, cancellationToken);
            var desiredHash = Sha256(desiredBytes);
            var currentHash = exists ? await FileSha256Async(path, cancellationToken) : null;
            if (!string.Equals(currentHash, desiredHash, StringComparison.OrdinalIgnoreCase))
            {
                actions.Add(CreateAction(
                    "files.managed",
                    exists ? "Обновить файл" : "Создать файл",
                    path,
                    exists ? "Средний" : "Низкий",
                    destructive: false,
                    supportsRollback: true,
                    blocked: false,
                    currentHash,
                    desiredHash,
                    exists
                        ? "Обновить управляемый файл после backup."
                        : "Создать управляемый файл атомарной записью."));
            }
        }
    }

    private async Task<string?> ReadCurrentAsync(string provider, string operation, string resource,
        CancellationToken cancellationToken)
    {
        if (provider == "git.config")
            return await _git.ReadGlobalAsync(resource, cancellationToken);
        if (provider == "powershell.modules")
            return await _modules.ReadInstalledVersionAsync(resource, cancellationToken);
        SafePaths.RejectLinks(resource);
        if (operation.Contains("каталог", StringComparison.OrdinalIgnoreCase))
            return Directory.Exists(resource) ? "exists" : null;
        return File.Exists(resource) ? await FileSha256Async(resource, cancellationToken) : null;
    }

    private async Task ValidateActionAsync(WorkspaceAction action, byte[]? bytes, OwnershipLedger ownership,
        CancellationToken cancellationToken)
    {
        if (action.Destructive && !Owns(ownership, OwnershipKeyForAction(action)))
            throw new InvalidOperationException($"Ownership изменился: {action.Resource}. Постройте новый план.");
        var current = await ReadCurrentAsync(action.Provider, action.Operation, action.Resource, cancellationToken);
        if (!string.Equals(current, action.Current, StringComparison.Ordinal))
            throw new InvalidOperationException($"Ресурс изменился после построения плана: {action.Resource}.");
        if (action.Provider != "files.managed")
            return;
        if (action.Operation.Contains("каталог", StringComparison.OrdinalIgnoreCase))
        {
            if (action.Destructive && current is not null && Directory.EnumerateFileSystemEntries(action.Resource).Any())
                throw new InvalidOperationException("Каталог больше не пуст.");
        }
        else if (!action.Destructive && (bytes is null ||
            !string.Equals(Sha256(bytes), action.Desired, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("Контрольная сумма содержимого файла не совпадает.");
    }

    private async Task PrepareActionAsync(WorkspaceAction action, byte[]? bytes, WorkspaceTransactionEntry entry,
        string transactionDirectory, OwnershipLedger ownership, CancellationToken cancellationToken)
    {
        await ValidateActionAsync(action, bytes, ownership, cancellationToken);
        entry.Existed = action.Current is not null;
        if (action.Provider == "git.config" || action.Provider == "powershell.modules")
            entry.PreviousValue = action.Current;
        else if (action.Provider == "files.managed" && !action.Operation.Contains("каталог", StringComparison.OrdinalIgnoreCase)
            && entry.Existed)
        {
            var backupPath = Path.Combine(transactionDirectory, "files", action.Id + ".backup");
            await TransactionSafety.WriteDurableAsync(backupPath,
                await File.ReadAllBytesAsync(action.Resource, cancellationToken), cancellationToken);
            if (!string.Equals(await FileSha256Async(backupPath, cancellationToken), action.Current, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Файл изменился при создании backup.");
            entry.BackupPath = backupPath;
            entry.BackupSha256 = action.Current;
        }
    }

    private async Task ApplyActionAsync(
        WorkspaceAction action,
        WorkspacePowerShellModule? module,
        byte[]? desiredBytes,
        OwnershipLedger ownership,
        CancellationToken cancellationToken)
    {
        var ownershipKey = OwnershipKeyForAction(action);
        if (action.Provider == "files.managed") SafePaths.RejectLinks(action.Resource);
        if (action.Provider == "git.config")
        {
            if (action.Destructive)
                await _git.RemoveGlobalAsync(action.Resource, cancellationToken);
            else
                await _git.WriteGlobalAsync(action.Resource, action.Desired ?? string.Empty, cancellationToken);
        }
        else if (action.Provider == "powershell.modules")
        {
            if (module is null)
                throw new InvalidDataException("Отсутствует PowerShell module payload.");
            await _modules.InstallAsync(module.Name, module.MinimumVersion, module.Repository, cancellationToken);
        }
        else if (action.Operation.Contains("каталог", StringComparison.OrdinalIgnoreCase))
        {
            if (action.Destructive)
                Directory.Delete(action.Resource, recursive: false);
            else
                Directory.CreateDirectory(action.Resource);
        }
        else if (action.Destructive)
        {
            File.Delete(action.Resource);
        }
        else
        {
            await TransactionSafety.WriteDurableAsync(action.Resource,
                desiredBytes ?? throw new InvalidDataException("Отсутствует подготовленное содержимое файла."),
                cancellationToken);
        }

        if (action.Destructive)
            RemoveOwnership(ownership, ownershipKey);
        else
            AddOwnership(ownership, ownershipKey);
    }

    private async Task VerifyActionAsync(
        WorkspaceAction action, WorkspacePowerShellModule? module, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        bool match;
        if (action.Provider == "files.managed") SafePaths.RejectLinks(action.Resource);
        if (action.Provider == "git.config")
            match = string.Equals(await _git.ReadGlobalAsync(action.Resource, cancellationToken), action.Desired, StringComparison.Ordinal);
        else if (action.Provider == "powershell.modules")
            match = VersionSatisfies(await _modules.ReadInstalledVersionAsync(action.Resource, cancellationToken),
                module?.MinimumVersion);
        else if (action.Operation.Contains("каталог", StringComparison.OrdinalIgnoreCase))
            match = Directory.Exists(action.Resource) != action.Destructive;
        else
            match = action.Destructive ? !File.Exists(action.Resource) : File.Exists(action.Resource)
                && string.Equals(await FileSha256Async(action.Resource, cancellationToken), action.Desired, StringComparison.OrdinalIgnoreCase);
        if (!match)
            throw new InvalidOperationException($"Не пройдена проверка результата: {action.Resource}.");
    }

    private async Task<(int Restored, int Skipped)> RollbackEntriesAsync(
        string transactionPath, WorkspaceTransaction transaction, OwnershipLedger ownership, List<string> messages)
    {
        var restored = 0;
        var skipped = 0;
        foreach (var entry in transaction.Actions.AsEnumerable().Reverse())
        {
            if (entry.Status is "pending" or "not-started" or "rolled-back")
                continue;
            if (!entry.SupportsRollback || entry.Status == "failed")
            {
                // Старый manifest 1.0.0 не гарантирует наличие checkpoint для failed.
                skipped++;
                messages.Add($"[ПРОПУЩЕНО] {entry.Resource}: необратимое или неопределённое действие.");
                continue;
            }
            try
            {
                entry.Status = "running";
                await SaveTransactionAsync(transactionPath, transaction, CancellationToken.None);
                await RollbackEntryAsync(entry, ownership, CancellationToken.None);
                await SaveOwnershipAsync(ownership, CancellationToken.None);
                entry.Status = "rolled-back";
                restored++;
                messages.Add($"[ВОССТАНОВЛЕНО] {entry.Resource}");
            }
            catch (Exception exception) when (IsExpectedFailure(exception))
            {
                entry.Status = "rollback-failed";
                entry.Message = exception.Message;
                skipped++;
                messages.Add($"[ОШИБКА ОТКАТА] {entry.Resource}: {exception.Message}");
            }
            await SaveTransactionAsync(transactionPath, transaction, CancellationToken.None);
        }
        return (restored, skipped);
    }

    private async Task RollbackEntryAsync(
        WorkspaceTransactionEntry entry,
        OwnershipLedger ownership,
        CancellationToken cancellationToken)
    {
        var ownershipKey = OwnershipKeyForTransactionEntry(entry);
        if (entry.Provider == "files.managed") SafePaths.RejectLinks(entry.Resource);
        if (entry.Provider == "git.config")
        {
            if (entry.Existed)
            {
                await _git.WriteGlobalAsync(entry.Resource, entry.PreviousValue ?? string.Empty, cancellationToken);
            }
            else
            {
                await _git.RemoveGlobalAsync(entry.Resource, cancellationToken);
            }
        }
        else if (entry.Provider == "files.managed"
            && entry.Operation.Contains("каталог", StringComparison.OrdinalIgnoreCase))
        {
            if (entry.Existed)
            {
                Directory.CreateDirectory(entry.Resource);
            }
            else if (Directory.Exists(entry.Resource))
            {
                if (Directory.EnumerateFileSystemEntries(entry.Resource).Any())
                    throw new IOException("Созданный каталог больше не пуст; удаление запрещено.");
                Directory.Delete(entry.Resource, recursive: false);
            }
        }
        else if (entry.Provider == "files.managed")
        {
            if (entry.Existed)
            {
                if (string.IsNullOrWhiteSpace(entry.BackupPath) || !File.Exists(entry.BackupPath))
                    throw new IOException("Резервная копия файла не найдена.");
                SafePaths.RejectLinks(entry.BackupPath);
                var backupBytes = await File.ReadAllBytesAsync(entry.BackupPath, cancellationToken);
                if (entry.BackupSha256 is not null
                    && !string.Equals(Sha256(backupBytes), entry.BackupSha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Контрольная сумма backup не совпадает.");
                await TransactionSafety.WriteDurableAsync(entry.Resource, backupBytes, cancellationToken);
            }
            else if (!entry.Existed && File.Exists(entry.Resource))
            {
                File.Delete(entry.Resource);
            }
        }

        if (entry.WasOwned)
        {
            AddOwnership(ownership, ownershipKey);
        }
        else
        {
            RemoveOwnership(ownership, ownershipKey);
        }
    }

    private async Task<LoadedWorkspaceManifest> LoadManifestAsync(
        string manifestPath,
        CancellationToken cancellationToken, ProfileLoadOptions? profileOptions)
    {
        if (string.IsNullOrWhiteSpace(manifestPath))
        {
            throw new ArgumentException("Не указан Workspace manifest.", nameof(manifestPath));
        }

        var fullPath = Path.GetFullPath(manifestPath);
        SafePaths.RejectLinks(fullPath);
        if (Path.GetExtension(fullPath).ToLowerInvariant() is ".yaml" or ".yml")
        {
            var profile = await new ProfileEngine().LoadAsync(fullPath, profileOptions ?? new ProfileLoadOptions(), cancellationToken);
            var validation = new ProfileValidator().Validate(profile.Profile);
            if (!validation.IsValid)
                throw new InvalidDataException(string.Join("; ", validation.Issues.Select(issue => issue.Message)));
            return FromProfile(profile);
        }
        var json = await File.ReadAllTextAsync(fullPath, cancellationToken);
        var manifest = JsonSerializer.Deserialize<WorkspaceManifest>(json, JsonOptions)
            ?? throw new InvalidDataException("Workspace manifest пуст или повреждён.");
        return new LoadedWorkspaceManifest(
            fullPath,
            Path.GetDirectoryName(fullPath) ?? Environment.CurrentDirectory,
            manifest);
    }

    private static LoadedWorkspaceManifest FromProfile(LoadedProfile profile)
    {
        if (profile.Profile.SchemaVersion != 2 || profile.Workspace is not { } workspace)
            throw new InvalidDataException("YAML Workspace требует schemaVersion: 2.");
        var path = profile.SourceGraph!.RootPath;
        return new LoadedWorkspaceManifest(path, Path.GetDirectoryName(path)!, new WorkspaceManifest
        {
            Name = profile.Profile.Metadata.Name,
            Git = workspace.Git.Select(item => new WorkspaceGitEntry
                { Key = item.Key, Value = item.Value, State = item.State }).ToList(),
            PowerShellModules = workspace.PowerShellModules.Select(item => new WorkspacePowerShellModule
                { Name = item.Name, State = item.State, MinimumVersion = item.MinimumVersion, Repository = item.Repository }).ToList(),
            Directories = workspace.Directories.Select(item => new WorkspaceDirectoryEntry
                { Path = item.Path, State = item.State }).ToList(),
            Files = workspace.Files.Select(item => new WorkspaceFileEntry
                { Path = item.Path, State = item.State, Content = item.Content, Source = item.Source,
                    Encoding = item.Encoding, SnapshotBytes = item.SnapshotBytes }).ToList()
        });
    }

    private static List<string> ValidateManifest(WorkspaceManifest manifest, string manifestPath)
    {
        var issues = new List<string>();
        if (manifest.SchemaVersion != ManifestSchemaVersion)
        {
            issues.Add($"{manifestPath}: поддерживается только schemaVersion 1.");
        }

        if (string.IsNullOrWhiteSpace(manifest.Name))
        {
            issues.Add("Укажите name для Workspace manifest.");
        }

        foreach (var entry in manifest.Git)
        {
            if (string.IsNullOrWhiteSpace(entry.Key))
            {
                issues.Add("Git entry содержит пустой key.");
            }
            ValidateState(entry.State, $"Git '{entry.Key}'", issues);
            if (!IsAbsent(entry.State) && entry.Value is null)
            {
                issues.Add($"Git '{entry.Key}': для state=present необходимо value.");
            }
        }

        foreach (var module in manifest.PowerShellModules)
        {
            if (string.IsNullOrWhiteSpace(module.Name))
            {
                issues.Add("PowerShell module содержит пустое имя.");
            }
            ValidateState(module.State, $"Module '{module.Name}'", issues);
            if (!string.IsNullOrWhiteSpace(module.MinimumVersion)
                && !Version.TryParse(module.MinimumVersion, out _))
            {
                issues.Add($"Module '{module.Name}': minimumVersion имеет неверный формат.");
            }
        }

        foreach (var directory in manifest.Directories)
        {
            if (string.IsNullOrWhiteSpace(directory.Path))
            {
                issues.Add("Directory entry содержит пустой path.");
            }
            ValidateState(directory.State, $"Directory '{directory.Path}'", issues);
        }

        foreach (var file in manifest.Files)
        {
            if (string.IsNullOrWhiteSpace(file.Path))
            {
                issues.Add("File entry содержит пустой path.");
            }
            ValidateState(file.State, $"File '{file.Path}'", issues);
            if (!IsAbsent(file.State))
            {
                var sources = (file.Content is not null ? 1 : 0)
                    + (!string.IsNullOrWhiteSpace(file.Source) ? 1 : 0);
                if (sources != 1)
                {
                    issues.Add($"File '{file.Path}': укажите ровно одно из content или source.");
                }
                if (!file.Encoding.Equals("utf-8", StringComparison.OrdinalIgnoreCase))
                {
                    issues.Add($"File '{file.Path}': поддерживается только utf-8.");
                }
            }
        }

        var duplicates = manifest.Files.Select(item => $"file:{item.Path}")
            .Concat(manifest.Directories.Select(item => $"directory:{item.Path}"))
            .Concat(manifest.Git.Select(item => $"git:{item.Key}"))
            .Concat(manifest.PowerShellModules.Select(item => $"module:{item.Name}"))
            .GroupBy(value => value, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() > 1)
            .Select(group => group.Key);
        foreach (var duplicate in duplicates)
        {
            issues.Add($"Ресурс объявлен несколько раз: {duplicate}.");
        }

        return issues;
    }

    private static void ValidateState(string state, string resource, ICollection<string> issues)
    {
        if (!state.Equals("present", StringComparison.OrdinalIgnoreCase)
            && !state.Equals("absent", StringComparison.OrdinalIgnoreCase))
        {
            issues.Add($"{resource}: state должен быть present или absent.");
        }
    }

    private async Task<OwnershipLedger> LoadOwnershipAsync(CancellationToken cancellationToken)
    {
        if (!File.Exists(_ownershipPath))
        {
            return new OwnershipLedger { SchemaVersion = OwnershipSchemaVersion };
        }

        var json = await File.ReadAllTextAsync(_ownershipPath, cancellationToken);
        RequireSchemaVersion(json, OwnershipSchemaVersion, "Ownership ledger");
        using var document = JsonDocument.Parse(json);
        var resources = document.RootElement.EnumerateObject().FirstOrDefault(property =>
            property.Name.Equals("resources", StringComparison.OrdinalIgnoreCase));
        if (resources.Value.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("Ownership ledger: отсутствует массив ресурсов.");
        var ledger = JsonSerializer.Deserialize<OwnershipLedger>(json, JsonOptions)
            ?? throw new InvalidDataException("Ownership ledger повреждён.");
        if (ledger.Resources.Any(item => string.IsNullOrWhiteSpace(item) ||
            !new[] { "git:", "module:", "file:", "directory:" }.Any(prefix =>
                item.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && item.Length > prefix.Length)))
            throw new InvalidDataException("Ownership ledger содержит недопустимые идентификаторы.");

        ledger.Resources = ledger.Resources
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(item => item, StringComparer.OrdinalIgnoreCase)
            .ToList();
        return ledger;
    }

    private static void RequireSchemaVersion(string json, int expected, string label)
    {
        using var document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException($"{label}: ожидался JSON-объект.");
        var schema = document.RootElement.EnumerateObject().FirstOrDefault(property =>
            property.Name.Equals("schemaVersion", StringComparison.OrdinalIgnoreCase));
        if (schema.Value.ValueKind != JsonValueKind.Number || !schema.Value.TryGetInt32(out var version) || version != expected)
            throw new InvalidDataException($"{label}: неподдерживаемая или отсутствующая schemaVersion.");
    }

    private async Task SaveOwnershipAsync(
        OwnershipLedger ownership,
        CancellationToken cancellationToken)
    {
        ownership.SchemaVersion = OwnershipSchemaVersion;
        ownership.UpdatedAt = DateTimeOffset.UtcNow;
        ownership.Resources = ownership.Resources
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(item => item, StringComparer.OrdinalIgnoreCase)
            .ToList();
        await WriteJsonAtomicallyAsync(_ownershipPath, ownership, cancellationToken);
    }

    private static Task SaveTransactionAsync(
        string path,
        WorkspaceTransaction transaction,
        CancellationToken cancellationToken)
        => WriteJsonAtomicallyAsync(path, transaction, cancellationToken);

    private async Task<WorkspacePlanReport> WritePlanReportsAsync(
        WorkspacePlanReport report,
        string? reportDirectory,
        CancellationToken cancellationToken)
    {
        var directory = ResolveReportDirectory(reportDirectory);
        var stem = $"{DateTimeOffset.UtcNow:yyyyMMdd-HHmmss-fffffff}-workspace-plan-{Slug(report.Name)}";
        var jsonPath = Path.Combine(directory, stem + ".json");
        var markdownPath = Path.Combine(directory, stem + ".md");
        var final = report with { JsonReportPath = jsonPath, MarkdownReportPath = markdownPath };
        await WriteJsonAtomicallyAsync(jsonPath, final, cancellationToken);
        await WriteTextAtomicallyAsync(markdownPath, BuildPlanMarkdown(final), cancellationToken);
        return final;
    }

    private async Task<WorkspaceExecutionReport> WriteExecutionReportsAsync(
        WorkspaceExecutionReport report,
        string? reportDirectory,
        CancellationToken cancellationToken)
    {
        var directory = ResolveReportDirectory(reportDirectory);
        var stem = $"{DateTimeOffset.UtcNow:yyyyMMdd-HHmmss-fffffff}-workspace-apply-{Slug(report.Name)}";
        var jsonPath = Path.Combine(directory, stem + ".json");
        var markdownPath = Path.Combine(directory, stem + ".md");
        var final = report with { JsonReportPath = jsonPath, MarkdownReportPath = markdownPath };
        await WriteJsonAtomicallyAsync(jsonPath, final, cancellationToken);
        await WriteTextAtomicallyAsync(markdownPath, BuildExecutionMarkdown(final), cancellationToken);
        return final;
    }

    private string ResolveReportDirectory(string? reportDirectory)
        => string.IsNullOrWhiteSpace(reportDirectory)
            ? Path.Combine(_homeDirectory, "reports", "workspace")
            : Path.GetFullPath(reportDirectory);

    private static WorkspaceAction CreateAction(
        string provider,
        string operation,
        string resource,
        string risk,
        bool destructive,
        bool supportsRollback,
        bool blocked,
        string? current,
        string? desired,
        string explanation)
        => new(
            StableActionId(provider, operation, resource),
            provider,
            operation,
            resource,
            risk,
            destructive,
            supportsRollback,
            blocked,
            current,
            desired,
            explanation);

    private static string StableActionId(string provider, string operation, string resource)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"{provider}|{operation}|{resource}"));
        return $"workspace-{Convert.ToHexString(hash.AsSpan(0, 8)).ToLowerInvariant()}";
    }

    private static string ResolveManagedPath(string value, string baseDirectory)
    {
        if (string.IsNullOrWhiteSpace(value) || value.IndexOf('\0') >= 0)
        {
            throw new InvalidDataException("Некорректный managed path.");
        }

        var expanded = SecretGuard.ExpandEnvironmentPath(value.Trim());
        if (expanded == "~")
        {
            expanded = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        }
        else if (expanded.StartsWith("~/", StringComparison.Ordinal)
            || expanded.StartsWith("~\\", StringComparison.Ordinal))
        {
            expanded = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                expanded[2..]);
        }

        return Path.GetFullPath(Path.IsPathRooted(expanded)
            ? expanded
            : Path.Combine(baseDirectory, expanded));
    }

    private static async Task<byte[]> ResolveDesiredFileBytesAsync(
        WorkspaceFileEntry file,
        string baseDirectory,
        CancellationToken cancellationToken)
    {
        if (file.SnapshotBytes is not null)
            return file.SnapshotBytes;
        if (file.Content is not null)
        {
            SecretGuard.RejectSecretReferences(file.Content);
            return new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(file.Content);
        }

        if (string.IsNullOrWhiteSpace(file.Source))
        {
            throw new InvalidDataException($"Для файла '{file.Path}' не указан content/source.");
        }

        var source = ResolveManagedPath(file.Source, baseDirectory);
        SafePaths.RejectLinks(source);
        var bytes = await File.ReadAllBytesAsync(source, cancellationToken);
        if (SecretGuard.LooksSensitiveValue(Encoding.UTF8.GetString(bytes)))
            throw new InvalidDataException("Workspace source содержит формат потенциального секрета.");
        return bytes;
    }

    private static async Task<string> FileSha256Async(
        string path,
        CancellationToken cancellationToken)
        => Sha256(await File.ReadAllBytesAsync(path, cancellationToken));

    private static string Sha256(byte[] bytes)
        => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    private static bool VersionSatisfies(string? current, string? minimum)
    {
        if (current is null)
        {
            return false;
        }
        if (string.IsNullOrWhiteSpace(minimum))
        {
            return true;
        }
        return Version.TryParse(current, out var currentVersion)
            && Version.TryParse(minimum, out var minimumVersion)
            && currentVersion.CompareTo(minimumVersion) >= 0;
    }

    private static bool IsAbsent(string state)
        => state.Equals("absent", StringComparison.OrdinalIgnoreCase);

    private static string OwnershipKey(string kind, string resource)
        => $"{kind}:{(OperatingSystem.IsWindows() ? resource.ToUpperInvariant() : resource)}";

    private static bool Owns(OwnershipLedger ownership, string key)
        => ownership.Resources.Contains(key, StringComparer.OrdinalIgnoreCase);

    private static string OwnershipKeyForAction(WorkspaceAction action)
        => action.Provider switch
        {
            "git.config" => OwnershipKey("git", action.Resource),
            "powershell.modules" => OwnershipKey("module", action.Resource),
            _ when action.Operation.Contains("каталог", StringComparison.OrdinalIgnoreCase)
                => OwnershipKey("directory", action.Resource),
            _ => OwnershipKey("file", action.Resource)
        };

    private static string OwnershipKeyForTransactionEntry(WorkspaceTransactionEntry entry)
        => entry.Provider switch
        {
            "git.config" => OwnershipKey("git", entry.Resource),
            "powershell.modules" => OwnershipKey("module", entry.Resource),
            _ when entry.Operation.Contains("каталог", StringComparison.OrdinalIgnoreCase)
                => OwnershipKey("directory", entry.Resource),
            _ => OwnershipKey("file", entry.Resource)
        };

    private static void AddOwnership(OwnershipLedger ownership, string value)
    {
        if (!Owns(ownership, value))
        {
            ownership.Resources.Add(value);
        }
    }

    private static void RemoveOwnership(OwnershipLedger ownership, string value)
        => ownership.Resources.RemoveAll(item => item.Equals(value, StringComparison.OrdinalIgnoreCase));

    private static bool PathEquals(string left, string right)
        => left.Equals(
            right,
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    private static bool IsExpectedFailure(Exception exception)
        => exception is IOException
            or UnauthorizedAccessException
            or InvalidDataException
            or InvalidOperationException
            or PlatformNotSupportedException
            or System.ComponentModel.Win32Exception;

    private static string BuildPlanMarkdown(WorkspacePlanReport report)
    {
        var text = new StringBuilder();
        text.AppendLine($"# План Workspace Control: {report.Name}")
            .AppendLine()
            .AppendLine($"- Создан: `{report.PlannedAt:O}`")
            .AppendLine($"- Manifest: `{report.ManifestPath}`")
            .AppendLine($"- Валидный: **{report.IsValid}**")
            .AppendLine($"- Providers доступны: **{report.IsSupported}**")
            .AppendLine($"- Изменений: **{report.Changes}**")
            .AppendLine($"- Удалений: **{report.DestructiveChanges}**")
            .AppendLine($"- Необратимых действий: **{report.IrreversibleChanges}**")
            .AppendLine()
            .AppendLine("## Действия")
            .AppendLine()
            .AppendLine("| Provider | Операция | Риск | Ресурс | Rollback |")
            .AppendLine("|---|---|---|---|---|");
        foreach (var action in report.Actions)
        {
            text.AppendLine($"| {EscapeMarkdown(action.Provider)} | {EscapeMarkdown(action.Operation)} | {action.Risk} | `{EscapeMarkdown(action.Resource)}` | {(action.SupportsRollback ? "да" : "нет")} |");
        }
        foreach (var diagnostic in report.Diagnostics)
        {
            text.AppendLine($"- {diagnostic}");
        }
        return text.ToString();
    }

    private static string BuildExecutionMarkdown(WorkspaceExecutionReport report)
    {
        var text = new StringBuilder();
        text.AppendLine($"# Результат Workspace Control: {report.Name}")
            .AppendLine()
            .AppendLine($"- Транзакция: `{report.TransactionId}`")
            .AppendLine($"- Успешно: **{report.Succeeded}**")
            .AppendLine($"- Автоматический откат: **{report.RolledBack}**")
            .AppendLine($"- Применено: **{report.AppliedActions}**")
            .AppendLine($"- Ошибок: **{report.FailedActions}**")
            .AppendLine($"- Transaction manifest: `{report.TransactionPath}`")
            .AppendLine()
            .AppendLine("## Журнал")
            .AppendLine();
        foreach (var message in report.Messages)
        {
            text.AppendLine($"- {message}");
        }
        return text.ToString();
    }

    private static string EscapeMarkdown(string value)
        => value.Replace("|", "\\|", StringComparison.Ordinal)
            .Replace("`", "'", StringComparison.Ordinal);

    private static string Slug(string value)
    {
        var normalized = new string(value
            .ToLowerInvariant()
            .Select(character => char.IsLetterOrDigit(character) ? character : '-')
            .ToArray());
        normalized = Regex.Replace(normalized, "-+", "-").Trim('-');
        return string.IsNullOrWhiteSpace(normalized)
            ? "workspace"
            : normalized[..Math.Min(normalized.Length, 60)];
    }

    private static async Task WriteJsonAtomicallyAsync(
        string path,
        object value,
        CancellationToken cancellationToken)
    {
        await TransactionSafety.WriteDurableAsync(path,
            JsonSerializer.SerializeToUtf8Bytes(value, JsonOptions), cancellationToken);
    }

    private static async Task WriteTextAtomicallyAsync(
        string path,
        string value,
        CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporaryPath = path + $".{Guid.NewGuid():N}.tmp";
        await File.WriteAllTextAsync(
            temporaryPath,
            value,
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
            cancellationToken);
        File.Move(temporaryPath, path, overwrite: true);
    }

    private sealed record LoadedWorkspaceManifest(
        string FullPath,
        string Directory,
        WorkspaceManifest Manifest);

    private sealed record OwnershipLedger
    {
        public int SchemaVersion { get; set; } = OwnershipSchemaVersion;
        public DateTimeOffset? MigratedAt { get; set; }
        public DateTimeOffset? UpdatedAt { get; set; }
        public List<string> Resources { get; set; } = new();
    }

    private sealed record WorkspaceTransaction
    {
        public int SchemaVersion { get; set; } = TransactionSchemaVersion;
        public string TransactionId { get; set; } = string.Empty;
        public string ManifestPath { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public DateTimeOffset StartedAt { get; set; }
        public DateTimeOffset? CompletedAt { get; set; }
        public string Status { get; set; } = string.Empty;
        public List<WorkspaceTransactionEntry> Actions { get; set; } = new();
    }

    private sealed record WorkspaceTransactionEntry
    {
        public string ActionId { get; set; } = string.Empty;
        public string Provider { get; set; } = string.Empty;
        public string Operation { get; set; } = string.Empty;
        public string Resource { get; set; } = string.Empty;
        public bool SupportsRollback { get; set; }
        public bool Existed { get; set; }
        public bool WasOwned { get; set; }
        public string? PreviousValue { get; set; }
        public string? DesiredValue { get; set; }
        public string? BackupPath { get; set; }
        public string? BackupSha256 { get; set; }
        public string Status { get; set; } = "pending";
        public string? Message { get; set; }
    }
}
