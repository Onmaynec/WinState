using WinState.Apply;
using WinState.Domain.Configuration;
using WinState.Domain.Planning;
using WinState.Domain.Providers;
using WinState.Domain.Resources;
using WinState.Domain.Transactions;
using Xunit;

namespace WinState.Apply.Tests;

public sealed class ApplyEngineTests
{
    [Fact]
    public void BuildPlan_orders_dependencies_and_builds_risk_groups()
    {
        var engine = new ApplyEngine(
        [
            new FakeExecutor("provider-a"),
            new FakeExecutor("provider-b")
        ]);
        var first = Action("a", "provider-a", RiskLevel.Low);
        var second = Action(
            "b",
            "provider-b",
            RiskLevel.Medium,
            dependsOn: ["a"],
            administrator: true);

        var plan = engine.BuildPlan("profile", [second, first]);

        Assert.Equal(["a", "b"], plan.OrderedActions.Select(action => action.Id));
        Assert.Equal(RiskLevel.Medium, plan.MaximumRisk);
        Assert.True(plan.RequiresAdministrator);
        Assert.Equal(2, plan.RiskGroups.Count);
        Assert.Equal(["provider-a", "provider-b"], plan.Providers);
    }

    [Fact]
    public async Task Execute_rolls_back_previous_provider_when_later_provider_fails()
    {
        using var directory = new TemporaryDirectory();
        var firstExecutor = new FakeExecutor("provider-a");
        var secondExecutor = new FakeExecutor("provider-b", failOn: "b");
        var engine = new ApplyEngine([firstExecutor, secondExecutor]);
        var first = Action("a", "provider-a", RiskLevel.Low);
        var second = Action(
            "b",
            "provider-b",
            RiskLevel.Low,
            dependsOn: ["a"]);

        var report = await engine.ExecuteAsync(
            new ApplyEngineRequest(
                "profile",
                directory.Path,
                directory.Path,
                [second, first],
                new ApplyEngineOptions()),
            CancellationToken.None);

        Assert.Equal(TransactionStatus.RolledBack, report.Status);
        Assert.True(report.RolledBack);
        Assert.False(firstExecutor.Contains("a"));
        Assert.Contains(report.Results, result =>
            result.ActionId == "a" && result.Status == ActionStatus.RolledBack);
        Assert.Contains(report.Results, result =>
            result.ActionId == "b" && result.Status == ActionStatus.Failed);
        Assert.True(File.Exists(report.ManifestPath));
    }

    [Fact]
    public async Task Verification_failure_rolls_back_the_action_that_changed_state()
    {
        using var directory = new TemporaryDirectory();
        var executor = new FakeExecutor("provider-a", verifyFailure: true);
        var engine = new ApplyEngine([executor]);
        var report = await engine.ExecuteAsync(new ApplyEngineRequest(
            "profile", directory.Path, directory.Path, [Action("a", "provider-a", RiskLevel.Low)],
            new ApplyEngineOptions()), CancellationToken.None);
        Assert.Equal(TransactionStatus.RolledBack, report.Status);
        Assert.False(executor.Contains("a"));
        Assert.Contains(report.Results, result => result.Status == ActionStatus.VerificationFailed);
        Assert.Equal(ActionStatus.RolledBack, report.Results.Last().Status);
        Assert.Equal(1, executor.RollbackCalls);
        await engine.RollbackAsync(report.ManifestPath, CancellationToken.None);
        Assert.Equal(1, executor.RollbackCalls);
    }

    [Fact]
    public async Task Cancellation_during_verification_restores_the_inflight_action()
    {
        using var directory = new TemporaryDirectory();
        using var cancellation = new CancellationTokenSource();
        var executor = new FakeExecutor("provider-a", cancelDuringVerification: cancellation);
        var engine = new ApplyEngine([executor]);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            engine.ExecuteAsync(new ApplyEngineRequest("profile", directory.Path, directory.Path,
                [Action("a", "provider-a", RiskLevel.Low)], new ApplyEngineOptions()), cancellation.Token));
        Assert.False(executor.Contains("a"));
        var transaction = Assert.Single(await engine.ListTransactionsAsync(directory.Path, CancellationToken.None));
        Assert.Equal(TransactionStatus.RolledBack, transaction.Status);
        Assert.Equal(ActionStatus.RolledBack, transaction.Results.Last().Status);
    }

    [Fact]
    public async Task Failed_rollback_is_reported_and_can_be_retried()
    {
        using var directory = new TemporaryDirectory();
        var executor = new FakeExecutor("provider-a", verifyFailure: true) { FailRollback = true };
        var engine = new ApplyEngine([executor]);
        var report = await engine.ExecuteAsync(new ApplyEngineRequest("profile", directory.Path, directory.Path,
            [Action("a", "provider-a", RiskLevel.Low)], new ApplyEngineOptions()), CancellationToken.None);
        Assert.Equal(TransactionStatus.RollbackFailed, report.Status);
        Assert.False(report.RolledBack);
        Assert.True(executor.Contains("a"));
        executor.FailRollback = false;
        var retry = await engine.RollbackAsync(report.ManifestPath, CancellationToken.None);
        Assert.True(retry.RolledBack);
        Assert.False(executor.Contains("a"));
    }

    [Fact]
    public async Task Rollback_rejects_unknown_schema()
    {
        using var directory = new TemporaryDirectory();
        var path = System.IO.Path.Combine(directory.Path, "transaction.json");
        await File.WriteAllTextAsync(path, """{"schemaVersion":999}""");
        var engine = new ApplyEngine([new FakeExecutor("provider-a")]);
        await Assert.ThrowsAsync<InvalidDataException>(() => engine.RollbackAsync(path, CancellationToken.None));
    }

    [Fact]
    public async Task Execute_marks_verified_graph_as_reboot_pending()
    {
        using var directory = new TemporaryDirectory();
        var executor = new FakeExecutor("provider-a");
        var engine = new ApplyEngine([executor]);
        var action = Action(
            "restart-sensitive",
            "provider-a",
            RiskLevel.Low,
            mayRequireReboot: true);

        var report = await engine.ExecuteAsync(
            new ApplyEngineRequest(
                "profile",
                directory.Path,
                directory.Path,
                [action],
                new ApplyEngineOptions()),
            CancellationToken.None);

        Assert.True(report.Succeeded);
        Assert.True(report.Verified);
        Assert.True(report.RebootRequired);
        Assert.Equal(TransactionStatus.SucceededRebootPending, report.Status);
    }

    [Fact]
    public void BuildPlan_rejects_cycles()
    {
        var engine = new ApplyEngine([new FakeExecutor("provider-a")]);
        var first = Action("a", "provider-a", RiskLevel.Low, dependsOn: ["b"]);
        var second = Action("b", "provider-a", RiskLevel.Low, dependsOn: ["a"]);

        var exception = Assert.Throws<InvalidDataException>(() =>
            engine.BuildPlan("profile", [first, second]));

        Assert.Contains("цикл", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CrashAtMutationBoundaryIsRecoverableWithoutReplay(bool afterMutation)
    {
        using var directory = new TemporaryDirectory();
        var executor = new FakeExecutor("provider-a") { CrashBeforeApply = !afterMutation, CrashAfterApply = afterMutation };
        var engine = new ApplyEngine([executor]);
        var actions = new[] { Action("a", "provider-a", RiskLevel.Low),
            Action("b", "provider-a", RiskLevel.Low, dependsOn: ["a"]) };
        await Assert.ThrowsAsync<SimulatedCrash>(() => engine.ExecuteAsync(new ApplyEngineRequest(
            "profile", directory.Path, directory.Path, actions, new ApplyEngineOptions()), CancellationToken.None));

        var restarted = new ApplyEngine([executor]);
        var transaction = Assert.Single(await restarted.ListTransactionsAsync(directory.Path, CancellationToken.None));
        Assert.Equal(TransactionStatus.Running, transaction.Status);
        Assert.Equal(ActionStatus.Running, transaction.Results.Last().Status);
        Assert.NotNull(Assert.Single(transaction.Checkpoints).Sha256);
        var path = System.IO.Path.Combine(directory.Path, "transactions", transaction.TransactionId, "transaction.json");
        await Assert.ThrowsAsync<InvalidOperationException>(() => restarted.ResumeAsync(path, CancellationToken.None));
        await Assert.ThrowsAsync<InvalidOperationException>(() => restarted.ExecuteAsync(new ApplyEngineRequest(
            "new", directory.Path, directory.Path, actions, new ApplyEngineOptions()), CancellationToken.None));
        executor.CrashBeforeApply = false;
        executor.CrashAfterApply = false;
        var recovered = await restarted.RecoverAsync(path, CancellationToken.None);
        if (afterMutation)
        {
            Assert.True(ApplyEngine.CanResume(recovered));
            Assert.True((await restarted.ResumeAsync(path, CancellationToken.None)).Succeeded);
            Assert.Equal(2, executor.ApplyCalls); // a was not replayed
        }
        else
        {
            Assert.False(ApplyEngine.CanResume(recovered));
            Assert.True((await restarted.RollbackAsync(path, CancellationToken.None)).RolledBack);
            Assert.False(executor.Contains("a"));
        }
    }

    [Fact]
    public async Task CrashDuringRollbackIsJournaledAndCanBeRetried()
    {
        using var directory = new TemporaryDirectory();
        var executor = new FakeExecutor("provider-a");
        var engine = new ApplyEngine([executor]);
        var request = new ApplyEngineRequest("profile", directory.Path, directory.Path,
            [Action("a", "provider-a", RiskLevel.Low)], new ApplyEngineOptions());
        var applied = await engine.ExecuteAsync(request, CancellationToken.None);
        executor.CrashDuringRollback = true;
        await Assert.ThrowsAsync<SimulatedCrash>(() => engine.RollbackAsync(applied.ManifestPath, CancellationToken.None));
        var interrupted = await engine.InspectAsync(applied.ManifestPath, CancellationToken.None);
        Assert.Equal(TransactionStatus.RollingBack, interrupted.Status);
        Assert.Equal(ActionStatus.RollbackRunning, interrupted.Results.Last().Status);
        await Assert.ThrowsAsync<InvalidOperationException>(() => engine.ExecuteAsync(request, CancellationToken.None));
        executor.CrashDuringRollback = false;
        Assert.True((await engine.RollbackAsync(applied.ManifestPath, CancellationToken.None)).RolledBack);
        Assert.False(executor.Contains("a"));
    }

    [Fact]
    public async Task TamperedCheckpointBlocksRollback()
    {
        using var directory = new TemporaryDirectory();
        var executor = new FakeExecutor("provider-a");
        var engine = new ApplyEngine([executor]);
        var applied = await engine.ExecuteAsync(new ApplyEngineRequest("profile", directory.Path, directory.Path,
            [Action("a", "provider-a", RiskLevel.Low)], new ApplyEngineOptions()), CancellationToken.None);
        var manifest = await engine.InspectAsync(applied.ManifestPath, CancellationToken.None);
        await File.WriteAllTextAsync(Assert.Single(manifest.Checkpoints).BackupReference, "tampered");
        var rollback = await engine.RollbackAsync(applied.ManifestPath, CancellationToken.None);
        Assert.Equal(TransactionStatus.RollbackFailed, rollback.Status);
        Assert.True(executor.Contains("a"));
        Assert.Equal(0, executor.RollbackCalls);
    }

    [Fact]
    public async Task LockAndNewerTransactionPreventConflictingWrites()
    {
        using var directory = new TemporaryDirectory();
        var executor = new FakeExecutor("provider-a");
        var engine = new ApplyEngine([executor]);
        var request = new ApplyEngineRequest("profile", directory.Path, directory.Path,
            [Action("a", "provider-a", RiskLevel.Low)], new ApplyEngineOptions());
        using (TransactionSafety.Acquire(directory.Path))
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => engine.ExecuteAsync(request, CancellationToken.None));
        }
        var first = await engine.ExecuteAsync(request, CancellationToken.None);
        var second = await engine.ExecuteAsync(request with { Actions = [Action("b", "provider-a", RiskLevel.Low)] },
            CancellationToken.None);
        await Assert.ThrowsAsync<InvalidOperationException>(() => engine.RollbackAsync(first.ManifestPath, CancellationToken.None));
        Assert.True(executor.Contains("a"));
        Assert.True((await engine.RollbackAsync(second.ManifestPath, CancellationToken.None)).RolledBack);
        Assert.True((await engine.RollbackAsync(first.ManifestPath, CancellationToken.None)).RolledBack);
    }

    [Fact]
    public async Task ManualAcknowledgementRetainsHistoryAndProtectsOlderTransactions()
    {
        using var directory = new TemporaryDirectory();
        var executor = new FakeExecutor("provider-a");
        var engine = new ApplyEngine([executor]);
        var request = new ApplyEngineRequest("profile", directory.Path, directory.Path,
            [Action("a", "provider-a", RiskLevel.Low)], new ApplyEngineOptions());
        var first = await engine.ExecuteAsync(request, CancellationToken.None);
        executor.CrashAfterApply = true;
        await Assert.ThrowsAsync<SimulatedCrash>(() => engine.ExecuteAsync(request with
            { Actions = [Action("b", "provider-a", RiskLevel.Low)] }, CancellationToken.None));
        var interrupted = (await engine.ListTransactionsAsync(directory.Path, CancellationToken.None)).First();
        var path = System.IO.Path.Combine(directory.Path, "transactions", interrupted.TransactionId, "transaction.json");
        var acknowledged = await engine.AcknowledgeAsync(path, CancellationToken.None);
        Assert.Equal(TransactionStatus.ManuallyAcknowledged, acknowledged.Status);
        Assert.Equal(ActionStatus.Running, acknowledged.Results.Last().Status);
        Assert.True(executor.Contains("b"));
        Assert.False(ApplyEngine.CanResume(acknowledged));
        await Assert.ThrowsAsync<InvalidOperationException>(() => engine.RollbackAsync(first.ManifestPath, CancellationToken.None));
        await Assert.ThrowsAsync<InvalidOperationException>(() => engine.RollbackAsync(path, CancellationToken.None));
        executor.CrashAfterApply = false;
        Assert.True((await engine.ExecuteAsync(request with
            { Actions = [Action("c", "provider-a", RiskLevel.Low)] }, CancellationToken.None)).Succeeded);
    }

    private sealed class SimulatedCrash : Exception { }

    private static PlannedAction Action(
        string id,
        string providerId,
        RiskLevel risk,
        IReadOnlyCollection<string>? dependsOn = null,
        bool administrator = false,
        bool mayRequireReboot = false)
        => new()
        {
            Id = id,
            ProviderId = providerId,
            Resource = new StateResource
            {
                ProviderId = providerId,
                ResourceType = "test",
                Identity = $"test://{providerId}/{id}",
                State = DesiredState.Configured
            },
            Operation = ActionType.Modify,
            Risk = risk,
            RequiresAdministrator = administrator,
            MayRequireReboot = mayRequireReboot,
            SupportsRollback = true,
            DependsOn = dependsOn ?? Array.Empty<string>(),
            Explanation = "test action"
        };

    private sealed class FakeExecutor : IApplyProviderExecutor
    {
        private readonly HashSet<string> _state = new(StringComparer.OrdinalIgnoreCase);
        private readonly string? _failOn;
        private readonly bool _verifyFailure;
        private readonly CancellationTokenSource? _cancelDuringVerification;

        public FakeExecutor(string providerId, string? failOn = null, bool verifyFailure = false,
            CancellationTokenSource? cancelDuringVerification = null)
        {
            ProviderId = providerId;
            _failOn = failOn;
            _verifyFailure = verifyFailure;
            _cancelDuringVerification = cancelDuringVerification;
        }

        public int ApplyCalls { get; private set; }
        public bool CrashBeforeApply { get; set; }
        public bool CrashAfterApply { get; set; }
        public bool CrashDuringRollback { get; set; }
        public int RollbackCalls { get; private set; }
        public bool FailRollback { get; set; }

        public string ProviderId { get; }
        public bool IsSupported => true;

        public bool Contains(string actionId) => _state.Contains(actionId);

        public async Task<RollbackPreparationResult> PrepareRollbackAsync(
            PlannedAction action,
            ProviderExecutionContext context,
            CancellationToken cancellationToken)
        {
            Directory.CreateDirectory(context.BackupDirectory);
            var path = System.IO.Path.Combine(
                context.BackupDirectory,
                $"{action.Id}.backup");
            await File.WriteAllTextAsync(path, "prepared", cancellationToken);
            return new RollbackPreparationResult(true, path, "prepared");
        }

        public Task<ActionExecutionResult> ApplyAsync(
            PlannedAction action,
            ProviderExecutionContext context,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (action.Id.Equals(_failOn, StringComparison.OrdinalIgnoreCase))
            {
                return Task.FromResult(new ActionExecutionResult(
                    ActionStatus.Failed,
                    "simulated failure",
                    Array.Empty<ProviderDiagnostic>()));
            }

            if (CrashBeforeApply)
                throw new SimulatedCrash();
            ApplyCalls++;
            _state.Add(action.Id);
            if (CrashAfterApply)
                throw new SimulatedCrash();
            return Task.FromResult(new ActionExecutionResult(
                ActionStatus.Succeeded,
                "applied",
                Array.Empty<ProviderDiagnostic>()));
        }

        public Task<VerificationResult> VerifyAsync(
            PlannedAction action,
            ProviderExecutionContext context,
            CancellationToken cancellationToken)
        {
            _cancelDuringVerification?.Cancel();
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(new VerificationResult(
                !_verifyFailure && _state.Contains(action.Id),
                _state.Contains(action.Id) ? "verified" : "missing"));
        }

        public Task<RollbackExecutionResult> RollbackAsync(
            RollbackAction action,
            ProviderExecutionContext context,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            RollbackCalls++;
            if (FailRollback)
                return Task.FromResult(new RollbackExecutionResult(false, "simulated rollback failure"));
            _state.Remove(action.ActionId);
            if (CrashDuringRollback)
                throw new SimulatedCrash();
            return Task.FromResult(new RollbackExecutionResult(true, "rolled back"));
        }
    }

    private sealed class TemporaryDirectory : IDisposable
    {
        public TemporaryDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "WinState.Apply.Tests",
                Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            if (Directory.Exists(Path))
            {
                Directory.Delete(Path, true);
            }
        }
    }
}
