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

            _state.Add(action.Id);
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
