using System.Text.Json;
using WinState.Domain.Configuration;
using WinState.Domain.Planning;
using WinState.Domain.Providers;
using WinState.Domain.Transactions;

namespace WinState.Apply;

public interface IApplyProviderExecutor
{
    string ProviderId { get; }
    bool IsSupported { get; }

    // Проверка актуальности плана перед созданием checkpoint, без изменений системы.
    Task ValidateBeforeApplyAsync(PlannedAction action, ProviderExecutionContext context,
        CancellationToken cancellationToken) => Task.CompletedTask;

    Task ValidateCheckpointAsync(PlannedAction action, string backupReference, CancellationToken cancellationToken)
        => Task.CompletedTask;

    Task<RollbackPreparationResult> PrepareRollbackAsync(
        PlannedAction action,
        ProviderExecutionContext context,
        CancellationToken cancellationToken);

    Task<ActionExecutionResult> ApplyAsync(
        PlannedAction action,
        ProviderExecutionContext context,
        CancellationToken cancellationToken);

    Task<VerificationResult> VerifyAsync(
        PlannedAction action,
        ProviderExecutionContext context,
        CancellationToken cancellationToken);

    Task<RollbackExecutionResult> RollbackAsync(
        RollbackAction action,
        ProviderExecutionContext context,
        CancellationToken cancellationToken);
}

public sealed record ApplyEngineOptions
{
    public bool AutomaticRollback { get; init; } = true;
    public bool AllowAdministrator { get; init; }
    public bool AllowCritical { get; init; }
    public bool AllowIrreversible { get; init; }
    public bool AllowReboot { get; init; }
    public bool AllowWorkspaceDelete { get; init; }
    public bool AllowWorkspaceModules { get; init; }
}

public sealed record ApplyEngineRequest(
    string ProfileId,
    string WorkingDirectory,
    string BackupRoot,
    IReadOnlyCollection<PlannedAction> Actions,
    ApplyEngineOptions Options,
    bool IsElevated = false);

public sealed record ApplyRiskGroup(
    RiskLevel Risk,
    int Actions,
    int AdministratorActions,
    int IrreversibleActions,
    int RebootActions);

public sealed record UnifiedApplyPlan(
    string ProfileId,
    IReadOnlyList<PlannedAction> OrderedActions,
    IReadOnlyList<ApplyRiskGroup> RiskGroups,
    IReadOnlyList<string> Providers,
    bool RequiresAdministrator,
    bool RequiresReboot,
    bool ContainsIrreversible,
    RiskLevel MaximumRisk);

public sealed record ApplyCheckpoint(
    string ActionId,
    string ProviderId,
    string BackupReference,
    string? Sha256 = null);

public sealed record ApplyEngineActionResult(
    string ActionId,
    string ProviderId,
    ActionStatus Status,
    DateTimeOffset StartedAt,
    DateTimeOffset CompletedAt,
    string Message,
    string? BackupReference);

public sealed record ApplyEngineReport(
    string TransactionId,
    string ProfileId,
    TransactionStatus Status,
    DateTimeOffset StartedAt,
    DateTimeOffset CompletedAt,
    bool Succeeded,
    bool Verified,
    bool RolledBack,
    bool RebootRequired,
    string ManifestPath,
    IReadOnlyList<ApplyEngineActionResult> Results,
    string Message);

public sealed record ApplyTransactionManifest
{
    public int SchemaVersion { get; init; } = 2;
    public string TransactionId { get; init; } = string.Empty;
    public string ProfileId { get; init; } = string.Empty;
    public string WorkingDirectory { get; init; } = string.Empty;
    public DateTimeOffset StartedAt { get; init; }
    public DateTimeOffset? CompletedAt { get; init; }
    public TransactionStatus Status { get; init; } = TransactionStatus.Planned;
    public bool IsElevated { get; init; }
    public bool RebootRequired { get; init; }
    public ApplyEngineOptions Options { get; init; } = new();
    public IReadOnlyList<PlannedAction> Plan { get; init; } = Array.Empty<PlannedAction>();
    public IReadOnlyList<ApplyCheckpoint> Checkpoints { get; init; } = Array.Empty<ApplyCheckpoint>();
    public IReadOnlyList<ApplyEngineActionResult> Results { get; init; } = Array.Empty<ApplyEngineActionResult>();
}

/// <summary>
/// Общий transaction engine: execution graph, checkpoints, apply, verification,
/// resume, reboot-pending state и cross-provider rollback.
/// </summary>
public sealed class ApplyEngine
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private readonly IReadOnlyDictionary<string, IApplyProviderExecutor> _executors;

    public ApplyEngine(IEnumerable<IApplyProviderExecutor> executors)
    {
        ArgumentNullException.ThrowIfNull(executors);
        _executors = executors.ToDictionary(
            executor => executor.ProviderId,
            StringComparer.OrdinalIgnoreCase);
    }

    public IReadOnlyCollection<string> RegisteredProviders
        => _executors.Keys.OrderBy(value => value, StringComparer.OrdinalIgnoreCase).ToArray();

    public UnifiedApplyPlan BuildPlan(string profileId, IEnumerable<PlannedAction> actions)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(profileId);
        ArgumentNullException.ThrowIfNull(actions);

        var ordered = Sort(actions);
        var providers = ordered
            .Select(action => action.ProviderId)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(value => value, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var groups = ordered
            .GroupBy(action => action.Risk)
            .OrderBy(group => group.Key)
            .Select(group => new ApplyRiskGroup(
                group.Key,
                group.Count(),
                group.Count(action => action.RequiresAdministrator),
                group.Count(action => !action.SupportsRollback),
                group.Count(action => action.MayRequireReboot)))
            .ToArray();

        return new UnifiedApplyPlan(
            profileId,
            ordered,
            groups,
            providers,
            ordered.Any(action => action.RequiresAdministrator),
            ordered.Any(action => action.MayRequireReboot),
            ordered.Any(action => !action.SupportsRollback),
            ordered.Count == 0 ? RiskLevel.None : ordered.Max(action => action.Risk));
    }

    public async Task<ApplyEngineReport> ExecuteAsync(
        ApplyEngineRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var plan = BuildPlan(request.ProfileId, request.Actions);
        ValidatePolicy(plan, request.Options);
        ValidateProviders(plan.OrderedActions);

        if (plan.OrderedActions.Count == 0)
        {
            var now = DateTimeOffset.UtcNow;
            return new ApplyEngineReport(
                "no-op",
                request.ProfileId,
                TransactionStatus.Succeeded,
                now,
                now,
                true,
                true,
                false,
                false,
                string.Empty,
                Array.Empty<ApplyEngineActionResult>(),
                "Execution graph пуст: система уже соответствует профилю.");
        }

        using var transactionLock = TransactionSafety.Acquire(request.BackupRoot);
        await TransactionSafety.EnsureAllowedAsync(request.BackupRoot, null, null, cancellationToken);
        if (plan.RequiresAdministrator && (!request.IsElevated || !IsAdministrator()))
            throw new InvalidOperationException("Транзакция требует повышенных прав.");
        var transactionId = $"txn-{DateTimeOffset.UtcNow:yyyyMMddHHmmss}-{Guid.NewGuid():N}";
        var transactionDirectory = Path.Combine(request.BackupRoot, "transactions", transactionId);
        Directory.CreateDirectory(transactionDirectory);
        var manifestPath = Path.Combine(transactionDirectory, "transaction.json");
        var startedAt = DateTimeOffset.UtcNow;
        var manifest = new ApplyTransactionManifest
        {
            TransactionId = transactionId,
            ProfileId = request.ProfileId,
            WorkingDirectory = Path.GetFullPath(request.WorkingDirectory),
            StartedAt = startedAt,
            Status = TransactionStatus.Planned,
            IsElevated = request.IsElevated,
            Options = request.Options,
            Plan = plan.OrderedActions
        };
        await WriteManifestAsync(manifestPath, manifest, cancellationToken);
        return await ContinueAsync(manifestPath, manifest, cancellationToken);
    }

    public async Task<ApplyEngineReport> ResumeAsync(
        string manifestPath,
        CancellationToken cancellationToken)
    {
        var root = TransactionSafety.RootForManifest(manifestPath);
        using var transactionLock = TransactionSafety.Acquire(root);
        var manifest = await ReadManifestAsync(manifestPath, cancellationToken);
        await TransactionSafety.EnsureAllowedAsync(root, manifestPath, manifest.StartedAt, cancellationToken);
        EnsureElevation(manifest);
        if (manifest.Status is TransactionStatus.Succeeded
            or TransactionStatus.SucceededRebootPending
            or TransactionStatus.RolledBack
            or TransactionStatus.RollbackFailed)
        {
            throw new InvalidOperationException(
                $"Транзакция {manifest.TransactionId} уже завершена со статусом {manifest.Status}.");
        }

        if (!CanResume(manifest))
            throw new InvalidOperationException(
                "Транзакция содержит незавершённое действие или откат. Выполните transaction recover; если результат не подтверждён, требуется rollback и новый план.");

        ValidatePolicy(BuildPlan(manifest.ProfileId, manifest.Plan), manifest.Options);
        ValidateProviders(manifest.Plan);
        return await ContinueAsync(manifestPath, manifest, cancellationToken);
    }

    public async Task<ApplyEngineReport> RollbackAsync(
        string manifestPath,
        CancellationToken cancellationToken)
    {
        var root = TransactionSafety.RootForManifest(manifestPath);
        using var transactionLock = TransactionSafety.Acquire(root);
        var manifest = await ReadManifestAsync(manifestPath, cancellationToken);
        if (manifest.Status == TransactionStatus.ManuallyAcknowledged)
            throw new InvalidOperationException("Транзакция закрыта после ручной проверки; автоматический откат запрещён.");
        if (manifest.Status == TransactionStatus.RolledBack)
            return CreateReport(manifestPath, manifest, true, true, true, "Транзакция уже восстановлена.");
        await TransactionSafety.EnsureAllowedAsync(root, manifestPath, manifest.StartedAt, cancellationToken);
        EnsureElevation(manifest);
        ValidateProviders(manifest.Plan);
        var applied = LatestResults(manifest.Results)
            .Where(result => NeedsRollback(result.Status))
            .Select(result => result.ActionId)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var results = manifest.Results.ToList();
        manifest = manifest with { Status = TransactionStatus.RollingBack, CompletedAt = null };
        await WriteManifestAsync(manifestPath, manifest, cancellationToken);
        var rolledBack = await RollbackAppliedAsync(
            manifestPath,
            manifest,
            applied,
            results,
            cancellationToken);
        var completedAt = DateTimeOffset.UtcNow;
        var status = rolledBack
            ? TransactionStatus.RolledBack
            : TransactionStatus.RollbackFailed;
        manifest = manifest with
        {
            Status = status,
            CompletedAt = completedAt,
            Results = results
        };
        await WriteManifestAsync(manifestPath, manifest, CancellationToken.None);
        return CreateReport(
            manifestPath,
            manifest,
            rolledBack,
            rolledBack,
            rolledBack,
            rolledBack
                ? "Cross-provider rollback завершён."
                : "Cross-provider rollback выполнен не полностью.");
    }

    public Task<ApplyTransactionManifest> InspectAsync(string manifestPath, CancellationToken cancellationToken)
        => ReadManifestAsync(manifestPath, cancellationToken);

    public async Task<ApplyTransactionManifest> RecoverAsync(string manifestPath, CancellationToken cancellationToken)
    {
        var root = TransactionSafety.RootForManifest(manifestPath);
        using var transactionLock = TransactionSafety.Acquire(root);
        var manifest = await ReadManifestAsync(manifestPath, cancellationToken);
        if (manifest.Status is TransactionStatus.Succeeded or TransactionStatus.SucceededRebootPending
            or TransactionStatus.RolledBack or TransactionStatus.RollbackFailed or TransactionStatus.RollingBack
            or TransactionStatus.ManuallyAcknowledged)
            return manifest;
        await TransactionSafety.EnsureAllowedAsync(root, manifestPath, manifest.StartedAt, cancellationToken);
        EnsureElevation(manifest);
        ValidateProviders(manifest.Plan);
        var results = manifest.Results.ToList();
        var reboot = manifest.RebootRequired;
        foreach (var result in LatestResults(manifest.Results).Where(item => item.Status is ActionStatus.Running))
        {
            var action = manifest.Plan.Single(item => item.Id == result.ActionId);
            // Не признаём необратимое действие успешным только по приблизительной проверке.
            if (!action.SupportsRollback || manifest.SchemaVersion < 2)
                continue;
            var checkpoint = manifest.Checkpoints.SingleOrDefault(item => item.ActionId == action.Id);
            if (checkpoint is null)
                continue;
            await VerifyCheckpointAsync(manifestPath, manifest, checkpoint, cancellationToken);
            await GetExecutor(action.ProviderId).ValidateCheckpointAsync(action, checkpoint.BackupReference, cancellationToken);
            var verification = await GetExecutor(action.ProviderId).VerifyAsync(action,
                CreateContext(manifest.TransactionId, Path.GetDirectoryName(manifestPath)!, action.ProviderId,
                    manifest.IsElevated), cancellationToken);
            if (!verification.IsMatch)
                continue;
            results.Add(result with
            {
                Status = ActionStatus.Succeeded,
                CompletedAt = DateTimeOffset.UtcNow,
                Message = "Восстановлено по фактическому состоянию: " + verification.Message
            });
            reboot |= action.MayRequireReboot;
        }
        manifest = manifest with { Results = results, RebootRequired = reboot };
        await WriteManifestAsync(manifestPath, manifest, cancellationToken);
        return manifest;
    }

    public static bool CanResume(ApplyTransactionManifest manifest)
        => manifest.Status is not (TransactionStatus.Succeeded or TransactionStatus.SucceededRebootPending
            or TransactionStatus.RolledBack or TransactionStatus.RollbackFailed or TransactionStatus.RollingBack
            or TransactionStatus.ManuallyAcknowledged)
            && LatestResults(manifest.Results).All(result => result.Status is ActionStatus.Succeeded or ActionStatus.Skipped);

    /// <summary>
    /// Operator explicitly confirms manual review of incomplete/irreversible effects.
    /// Does not assert successful apply/rollback and never changes resources.
    /// </summary>
    public async Task<ApplyTransactionManifest> AcknowledgeAsync(string manifestPath, CancellationToken cancellationToken)
    {
        var root = TransactionSafety.RootForManifest(manifestPath);
        using var transactionLock = TransactionSafety.Acquire(root);
        var manifest = await ReadManifestAsync(manifestPath, cancellationToken);
        if (manifest.Status == TransactionStatus.ManuallyAcknowledged)
            return manifest;
        if (manifest.Status is TransactionStatus.Succeeded or TransactionStatus.SucceededRebootPending
            or TransactionStatus.RolledBack || CanResume(manifest))
            throw new InvalidOperationException("Закрытие вручную разрешено только для неоднозначных или не полностью восстановленных транзакций.");
        await TransactionSafety.EnsureAllowedAsync(root, manifestPath, manifest.StartedAt, cancellationToken);
        EnsureElevation(manifest);
        manifest = manifest with
        {
            Status = TransactionStatus.ManuallyAcknowledged,
            CompletedAt = DateTimeOffset.UtcNow
        };
        await WriteManifestAsync(manifestPath, manifest, cancellationToken);
        return manifest;
    }

    private static void EnsureElevation(ApplyTransactionManifest manifest)
    {
        if (!manifest.Plan.Any(action => action.RequiresAdministrator))
            return;
        if (!IsAdministrator())
            throw new InvalidOperationException("Для восстановления нужны права администратора Windows.");
    }

    public static bool IsAdministrator()
    {
        if (!OperatingSystem.IsWindows())
            return false;
        using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
        return new System.Security.Principal.WindowsPrincipal(identity)
            .IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
    }

    public async Task<IReadOnlyList<ApplyTransactionManifest>> ListTransactionsAsync(
        string backupRoot,
        CancellationToken cancellationToken)
    {
        var root = Path.Combine(backupRoot, "transactions");
        if (!Directory.Exists(root))
        {
            return Array.Empty<ApplyTransactionManifest>();
        }

        var transactions = new List<ApplyTransactionManifest>();
        foreach (var path in Directory.EnumerateDirectories(root)
            .Select(directory => Path.Combine(directory, "transaction.json")).Where(File.Exists))
        {
            cancellationToken.ThrowIfCancellationRequested();
            transactions.Add(await ReadManifestAsync(path, cancellationToken));
        }

        return transactions
            .OrderByDescending(transaction => transaction.StartedAt)
            .ThenBy(transaction => transaction.TransactionId, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private async Task<ApplyEngineReport> ContinueAsync(
        string manifestPath,
        ApplyTransactionManifest manifest,
        CancellationToken cancellationToken)
    {
        var completed = LatestResults(manifest.Results)
            .Where(result => result.Status is ActionStatus.Succeeded or ActionStatus.Skipped)
            .Select(result => result.ActionId)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var results = manifest.Results.ToList();
        var succeeded = true;
        var verified = true;
        var rolledBack = false;
        var rebootRequired = manifest.RebootRequired;
        string? failureMessage = null;

        manifest = manifest with { Status = TransactionStatus.Running, CompletedAt = null };
        await WriteManifestAsync(manifestPath, manifest, cancellationToken);

        try
        {
            foreach (var action in manifest.Plan)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (completed.Contains(action.Id))
                {
                    continue;
                }

                var executor = GetExecutor(action.ProviderId);
                var context = CreateContext(
                    manifest.TransactionId,
                    Path.GetDirectoryName(manifestPath)!,
                    action.ProviderId,
                    manifest.IsElevated);
                await executor.ValidateBeforeApplyAsync(action, context, cancellationToken);
                ApplyCheckpoint? checkpoint = null;
                if (action.SupportsRollback)
                {
                    var preparation = await executor.PrepareRollbackAsync(action, context, cancellationToken);
                    if (!preparation.IsSupported || string.IsNullOrWhiteSpace(preparation.BackupReference))
                        throw new InvalidDataException($"Не создан checkpoint для {action.Id}: {preparation.Message}");
                    var backupReference = Path.GetFullPath(preparation.BackupReference);
                    RequireContainedBackup(manifestPath, backupReference);
                    // Flush provider checkpoint before publishing WAL.
                    using (var backup = new FileStream(backupReference, FileMode.Open, FileAccess.ReadWrite, FileShare.Read))
                        backup.Flush(flushToDisk: true);
                    checkpoint = new ApplyCheckpoint(action.Id, action.ProviderId, backupReference,
                        await TransactionSafety.HashAsync(backupReference, cancellationToken));
                    manifest = manifest with { Checkpoints = manifest.Checkpoints
                        .Where(item => !item.ActionId.Equals(action.Id, StringComparison.OrdinalIgnoreCase))
                        .Append(checkpoint).ToArray() };
                }
                cancellationToken.ThrowIfCancellationRequested();
                var actionStartedAt = DateTimeOffset.UtcNow;
                // Сначала фиксируем намерение: даже если процесс завершится между
                // мутацией и verification, checkpoint остаётся доступным для rollback.
                results.Add(new ApplyEngineActionResult(
                    action.Id, action.ProviderId, ActionStatus.Running, actionStartedAt,
                    actionStartedAt, "Начато применение.", checkpoint?.BackupReference));
                manifest = manifest with { Results = results };
                await WriteManifestAsync(manifestPath, manifest, CancellationToken.None);
                completed.Add(action.Id);
                if (checkpoint is not null)
                {
                    await VerifyCheckpointAsync(manifestPath, manifest, checkpoint, cancellationToken);
                    await executor.ValidateCheckpointAsync(action, checkpoint.BackupReference, cancellationToken);
                }
                var applyResult = await executor.ApplyAsync(action, context, cancellationToken);
                if (applyResult.Status != ActionStatus.Succeeded)
                {
                    results.Add(new ApplyEngineActionResult(
                        action.Id,
                        action.ProviderId,
                        ActionStatus.Failed,
                        actionStartedAt,
                        DateTimeOffset.UtcNow,
                        applyResult.Message,
                        checkpoint?.BackupReference));
                    manifest = manifest with { Results = results.ToArray() };
                    await WriteManifestAsync(manifestPath, manifest, CancellationToken.None);
                    succeeded = false;
                    verified = false;
                    break;
                }

                var verification = await executor.VerifyAsync(action, context, cancellationToken);
                if (!verification.IsMatch)
                {
                    results.Add(new ApplyEngineActionResult(
                        action.Id,
                        action.ProviderId,
                        ActionStatus.VerificationFailed,
                        actionStartedAt,
                        DateTimeOffset.UtcNow,
                        verification.Message,
                        checkpoint?.BackupReference));
                    manifest = manifest with { Results = results.ToArray() };
                    await WriteManifestAsync(manifestPath, manifest, CancellationToken.None);
                    succeeded = false;
                    verified = false;
                    break;
                }

                results.Add(new ApplyEngineActionResult(
                    action.Id,
                    action.ProviderId,
                    ActionStatus.Succeeded,
                    actionStartedAt,
                    DateTimeOffset.UtcNow,
                    verification.Message,
                    checkpoint?.BackupReference));
                completed.Add(action.Id);
                rebootRequired |= action.MayRequireReboot;
                manifest = manifest with
                {
                    Results = results,
                    RebootRequired = rebootRequired
                };
                await WriteManifestAsync(manifestPath, manifest, cancellationToken);
            }
        }
        catch (OperationCanceledException)
        {
            succeeded = false;
            verified = false;
            if (manifest.Options.AutomaticRollback)
            {
                rolledBack = await RollbackAppliedAsync(
                    manifestPath,
                    manifest with { Results = results },
                    RollbackIds(results),
                    results,
                    CancellationToken.None);
            }

            var cancelledManifest = manifest with
            {
                Status = rolledBack ? TransactionStatus.RolledBack :
                    manifest.Options.AutomaticRollback && completed.Count > 0
                        ? TransactionStatus.RollbackFailed : TransactionStatus.Cancelled,
                CompletedAt = DateTimeOffset.UtcNow,
                Results = results,
                RebootRequired = rebootRequired
            };
            await WriteManifestAsync(manifestPath, cancelledManifest, CancellationToken.None);
            throw;
        }

        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
            or InvalidOperationException or InvalidDataException or ArgumentException
            or PlatformNotSupportedException or JsonException or System.ComponentModel.Win32Exception)
        {
            succeeded = false;
            verified = false;
            failureMessage = exception.Message;
            var active = LatestResults(results).LastOrDefault(result => result.Status == ActionStatus.Running);
            if (active is not null)
            {
                results.Add(active with
                {
                    Status = ActionStatus.Failed,
                    CompletedAt = DateTimeOffset.UtcNow,
                    Message = exception.Message
                });
            }
        }

        if (!succeeded && manifest.Options.AutomaticRollback)
        {
            rolledBack = await RollbackAppliedAsync(
                manifestPath,
                manifest with { Results = results },
                RollbackIds(results),
                results,
                CancellationToken.None);
        }

        var completedAt = DateTimeOffset.UtcNow;
        var status = succeeded
            ? rebootRequired && !manifest.Options.AllowReboot
                ? TransactionStatus.SucceededRebootPending
                : TransactionStatus.Succeeded
            : rolledBack
                ? TransactionStatus.RolledBack
                : manifest.Options.AutomaticRollback && completed.Count > 0
                    ? TransactionStatus.RollbackFailed
                    : results.Any(result => result.Status == ActionStatus.VerificationFailed)
                        ? TransactionStatus.VerificationFailed
                        : TransactionStatus.Failed;
        manifest = manifest with
        {
            Status = status,
            CompletedAt = completedAt,
            Results = results,
            RebootRequired = rebootRequired
        };
        await WriteManifestAsync(manifestPath, manifest, CancellationToken.None);

        return CreateReport(
            manifestPath,
            manifest,
            succeeded,
            verified,
            rolledBack,
            succeeded
                ? rebootRequired && !manifest.Options.AllowReboot
                    ? "Execution graph применён и проверен; требуется перезагрузка."
                    : "Execution graph применён и проверен."
                : rolledBack
                    ? "Execution graph завершился ошибкой; выполнен cross-provider rollback."
                        + (failureMessage is null ? string.Empty : " " + failureMessage)
                    : failureMessage ?? "Execution graph завершился ошибкой; rollback выполнен не полностью.");
    }

    private static IReadOnlySet<string> RollbackIds(IEnumerable<ApplyEngineActionResult> results)
        => LatestResults(results).Where(result => NeedsRollback(result.Status))
            .Select(result => result.ActionId).ToHashSet(StringComparer.OrdinalIgnoreCase);

    private static void RequireContainedBackup(string manifestPath, string backupReference)
    {
        var relative = Path.GetRelativePath(Path.GetDirectoryName(Path.GetFullPath(manifestPath))!,
            Path.GetFullPath(backupReference));
        if (Path.IsPathRooted(relative) || relative == ".." ||
            relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            throw new InvalidDataException("Checkpoint находится за пределами транзакции.");
    }

    private static async Task VerifyCheckpointAsync(string manifestPath, ApplyTransactionManifest manifest,
        ApplyCheckpoint checkpoint, CancellationToken cancellationToken)
    {
        RequireContainedBackup(manifestPath, checkpoint.BackupReference);
        if (!File.Exists(checkpoint.BackupReference))
            throw new InvalidDataException("Checkpoint отсутствует.");
        if (manifest.SchemaVersion >= 2 && string.IsNullOrWhiteSpace(checkpoint.Sha256))
            throw new InvalidDataException("Checkpoint не имеет SHA-256.");
        if (checkpoint.Sha256 is not null && !string.Equals(checkpoint.Sha256,
            await TransactionSafety.HashAsync(checkpoint.BackupReference, cancellationToken),
            StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Контрольная сумма checkpoint не совпадает.");
    }

    private async Task<bool> RollbackAppliedAsync(
        string manifestPath,
        ApplyTransactionManifest manifest,
        IReadOnlySet<string> applied,
        ICollection<ApplyEngineActionResult> results,
        CancellationToken cancellationToken)
    {
        var succeeded = true;
        manifest = manifest with { Status = TransactionStatus.RollingBack, CompletedAt = null, Results = results.ToArray() };
        await WriteManifestAsync(manifestPath, manifest, CancellationToken.None);
        foreach (var action in manifest.Plan.Reverse())
        {
            if (!applied.Contains(action.Id))
            {
                continue;
            }

            var checkpoint = manifest.Checkpoints.SingleOrDefault(item =>
                item.ActionId.Equals(action.Id, StringComparison.OrdinalIgnoreCase));
            if (checkpoint is null)
            {
                succeeded = false;
                results.Add(new ApplyEngineActionResult(
                    action.Id,
                    action.ProviderId,
                    ActionStatus.RollbackFailed,
                    DateTimeOffset.UtcNow,
                    DateTimeOffset.UtcNow,
                    "Checkpoint отсутствует.",
                    null));
                await WriteManifestAsync(manifestPath, manifest with { Results = results.ToArray() }, CancellationToken.None);
                continue;
            }

            var startedAt = DateTimeOffset.UtcNow;
            var context = CreateContext(
                manifest.TransactionId,
                Path.GetDirectoryName(manifestPath)!,
                action.ProviderId,
                manifest.IsElevated);
            RollbackExecutionResult rollback;
            try
            {
                await VerifyCheckpointAsync(manifestPath, manifest, checkpoint, cancellationToken);
                await GetExecutor(action.ProviderId).ValidateCheckpointAsync(action, checkpoint.BackupReference, cancellationToken);
                results.Add(new ApplyEngineActionResult(action.Id, action.ProviderId,
                    ActionStatus.RollbackRunning, startedAt, startedAt, "Начат откат.", checkpoint.BackupReference));
                await WriteManifestAsync(manifestPath, manifest with { Results = results.ToArray() }, CancellationToken.None);
                rollback = await GetExecutor(action.ProviderId).RollbackAsync(
                    new RollbackAction(action.Id, action.ProviderId, checkpoint.BackupReference),
                    context,
                    cancellationToken);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
                or InvalidOperationException or InvalidDataException or ArgumentException
            or PlatformNotSupportedException or JsonException or System.ComponentModel.Win32Exception)
            {
                rollback = new RollbackExecutionResult(false, exception.Message);
            }
            results.Add(new ApplyEngineActionResult(
                action.Id,
                action.ProviderId,
                rollback.Succeeded ? ActionStatus.RolledBack : ActionStatus.RollbackFailed,
                startedAt,
                DateTimeOffset.UtcNow,
                rollback.Message,
                checkpoint.BackupReference));
            succeeded &= rollback.Succeeded;
            await WriteManifestAsync(manifestPath, manifest with { Results = results.ToArray() }, CancellationToken.None);
            if (!rollback.Succeeded)
                break;
        }

        return succeeded;
    }

    private static IEnumerable<ApplyEngineActionResult> LatestResults(
        IEnumerable<ApplyEngineActionResult> results)
        => results.GroupBy(result => result.ActionId, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.Last());

    private static bool NeedsRollback(ActionStatus status)
        => status is ActionStatus.Running or ActionStatus.Succeeded or ActionStatus.Failed
            or ActionStatus.VerificationFailed or ActionStatus.RollbackFailed or ActionStatus.Cancelled or ActionStatus.RollbackRunning;

    private static ProviderExecutionContext CreateContext(
        string transactionId,
        string transactionDirectory,
        string providerId,
        bool isElevated)
    {
        var safeProviderId = string.Concat(providerId.Select(character =>
            Path.GetInvalidFileNameChars().Contains(character) ? '_' : character));
        var providerDirectory = Path.Combine(transactionDirectory, "providers", safeProviderId);
        Directory.CreateDirectory(providerDirectory);
        return new ProviderExecutionContext(
            transactionId,
            isElevated,
            providerDirectory);
    }

    private IApplyProviderExecutor GetExecutor(string providerId)
        => _executors.TryGetValue(providerId, out var executor)
            ? executor
            : throw new InvalidOperationException($"Provider executor не зарегистрирован: {providerId}.");

    private void ValidateProviders(IEnumerable<PlannedAction> actions)
    {
        foreach (var providerId in actions
            .Select(action => action.ProviderId)
            .Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var executor = GetExecutor(providerId);
            if (!executor.IsSupported)
            {
                throw new PlatformNotSupportedException(
                    $"Provider {providerId} недоступен на текущей платформе.");
            }
        }
    }

    private static void ValidatePolicy(UnifiedApplyPlan plan, ApplyEngineOptions options)
    {
        if (plan.OrderedActions.Any(action => action.Operation is ActionType.Unsupported or ActionType.Manual))
            throw new InvalidOperationException("Execution graph содержит неподдерживаемые или ручные действия.");
        if (plan.RequiresAdministrator && !options.AllowAdministrator)
        {
            throw new InvalidOperationException(
                "Execution graph содержит elevated actions. Требуется отдельное подтверждение.");
        }

        if (plan.MaximumRisk >= RiskLevel.Critical && !options.AllowCritical)
        {
            throw new InvalidOperationException(
                "Execution graph содержит Critical actions. Требуется отдельное разрешение.");
        }

        if (plan.ContainsIrreversible && !options.AllowIrreversible)
        {
            throw new InvalidOperationException(
                "Execution graph содержит действия без rollback. Требуется отдельное разрешение.");
        }
    }

    private static IReadOnlyList<PlannedAction> Sort(IEnumerable<PlannedAction> actions)
    {
        var items = actions.ToArray();
        var byId = new Dictionary<string, PlannedAction>(StringComparer.OrdinalIgnoreCase);
        foreach (var action in items)
        {
            ProviderContract.ValidateAction(action);
            if (string.IsNullOrWhiteSpace(action.Id) || action.Id.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
                || action.Id.Contains('/') || action.Id.Contains('\\') || action.Id is "." or "..")
                throw new InvalidDataException("Недопустимый action id.");
            if (!byId.TryAdd(action.Id, action))
            {
                throw new InvalidDataException($"Дублирующийся action id: {action.Id}.");
            }
        }

        foreach (var action in items)
        {
            foreach (var dependency in action.DependsOn)
            {
                if (!byId.ContainsKey(dependency))
                {
                    throw new InvalidDataException(
                        $"Action {action.Id} зависит от отсутствующего action {dependency}.");
                }
            }
        }

        var inDegree = items.ToDictionary(
            action => action.Id,
            action => action.DependsOn.Count,
            StringComparer.OrdinalIgnoreCase);
        var dependents = items.ToDictionary(
            action => action.Id,
            _ => new List<string>(),
            StringComparer.OrdinalIgnoreCase);
        foreach (var action in items)
        {
            foreach (var dependency in action.DependsOn)
            {
                dependents[dependency].Add(action.Id);
            }
        }

        var ready = new SortedSet<string>(
            inDegree.Where(pair => pair.Value == 0).Select(pair => pair.Key),
            StringComparer.OrdinalIgnoreCase);
        var ordered = new List<PlannedAction>(items.Length);
        while (ready.Count > 0)
        {
            var id = ready.Min!;
            ready.Remove(id);
            ordered.Add(byId[id]);
            foreach (var dependent in dependents[id].OrderBy(value => value, StringComparer.OrdinalIgnoreCase))
            {
                inDegree[dependent]--;
                if (inDegree[dependent] == 0)
                {
                    ready.Add(dependent);
                }
            }
        }

        if (ordered.Count != items.Length)
        {
            var cycle = inDegree
                .Where(pair => pair.Value > 0)
                .Select(pair => pair.Key)
                .OrderBy(value => value, StringComparer.OrdinalIgnoreCase);
            throw new InvalidDataException(
                $"Execution graph содержит цикл: {string.Join(" → ", cycle)}.");
        }

        return ordered;
    }

    private static ApplyEngineReport CreateReport(
        string manifestPath,
        ApplyTransactionManifest manifest,
        bool succeeded,
        bool verified,
        bool rolledBack,
        string message)
        => new(
            manifest.TransactionId,
            manifest.ProfileId,
            manifest.Status,
            manifest.StartedAt,
            manifest.CompletedAt ?? DateTimeOffset.UtcNow,
            succeeded,
            verified,
            rolledBack,
            manifest.RebootRequired,
            manifestPath,
            manifest.Results,
            message);

    private static async Task WriteManifestAsync(
        string path,
        ApplyTransactionManifest manifest,
        CancellationToken cancellationToken)
    {
        await TransactionSafety.WriteDurableAsync(path,
            JsonSerializer.SerializeToUtf8Bytes(manifest, JsonOptions), cancellationToken);
    }

    private static async Task<ApplyTransactionManifest> ReadManifestAsync(
        string path,
        CancellationToken cancellationToken)
    {
        if (!File.Exists(path))
        {
            throw new FileNotFoundException("Transaction manifest не найден.", path);
        }

        var json = await File.ReadAllTextAsync(path, cancellationToken);
        using var document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("Transaction manifest должен быть JSON-объектом.");
        var schema = document.RootElement.EnumerateObject()
            .FirstOrDefault(property => property.Name.Equals("schemaVersion", StringComparison.OrdinalIgnoreCase));
        if (schema.Value.ValueKind != JsonValueKind.Number || !schema.Value.TryGetInt32(out var version) || version is not (1 or 2))
        {
            throw new InvalidDataException("Неподдерживаемая schemaVersion транзакции.");
        }
        var manifest = JsonSerializer.Deserialize<ApplyTransactionManifest>(json, JsonOptions)
            ?? throw new InvalidDataException("Transaction manifest повреждён.");
        if (string.IsNullOrWhiteSpace(manifest.TransactionId) || manifest.Plan is null || manifest.Results is null
            || manifest.Checkpoints is null || manifest.Options is null
            || !string.Equals(manifest.TransactionId, Path.GetFileName(Path.GetDirectoryName(Path.GetFullPath(path))),
                StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Некорректный идентификатор или структура транзакции.");
        if (manifest.Plan.Any(action => action is null || string.IsNullOrWhiteSpace(action.Id)
                || action.Resource is null) || manifest.Results.Any(result => result is null)
            || manifest.Checkpoints.Any(checkpoint => checkpoint is null))
            throw new InvalidDataException("Журнал содержит пустые записи.");
        var ids = manifest.Plan.Select(action => action.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (ids.Count != manifest.Plan.Count || manifest.Results.Any(result => !ids.Contains(result.ActionId)
                || !Enum.IsDefined(result.Status))
            || manifest.Checkpoints.Any(checkpoint => !ids.Contains(checkpoint.ActionId))
            || manifest.Checkpoints.Select(item => item.ActionId).Distinct(StringComparer.OrdinalIgnoreCase).Count() != manifest.Checkpoints.Count
            || !Enum.IsDefined(manifest.Status))
            throw new InvalidDataException("Журнал не соответствует плану.");
        return manifest;
    }
}
