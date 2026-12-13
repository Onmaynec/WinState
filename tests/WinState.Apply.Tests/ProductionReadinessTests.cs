using WinState.App;
using WinState.App.Diagnostics;
using WinState.Apply;
using WinState.Domain.Configuration;
using WinState.Domain.Planning;
using WinState.Domain.Providers;
using WinState.Domain.Resources;
using WinState.Infrastructure.Configuration;
using Xunit;

namespace WinState.Apply.Tests;

public sealed class ProductionReadinessTests
{
    private static PlannedAction Action(int index) => new()
    {
        Id = $"a-{index:D6}", ProviderId = "sample.provider",
        Resource = new StateResource { ProviderId = "sample.provider", ResourceType = "sample.file",
            Identity = $"item-{index}", State = DesiredState.Present },
        Operation = ActionType.Create, Risk = RiskLevel.Low, Explanation = "sample",
        DependsOn = index == 0 ? [] : [$"a-{index - 1:D6}"]
    };

    [Fact]
    public void GraphRejectsForeignResourceAndUnknownRisk()
    {
        var engine = new ApplyEngine([]);
        var action = Action(0);
        Assert.Throws<InvalidDataException>(() => engine.BuildPlan("test",
            [action with { Resource = action.Resource with { ProviderId = "foreign" } }]));
        Assert.Throws<InvalidDataException>(() => engine.BuildPlan("test",
            [action with { Risk = (RiskLevel)(-1) }]));
        Assert.Throws<InvalidDataException>(() => engine.BuildPlan("test",
            [action with { Operation = (ActionType)999 }]));
        Assert.Throws<InvalidDataException>(() => engine.BuildPlan("test",
            [action with { Resource = action.Resource with { State = (DesiredState)999 } }]));
    }

    [Fact]
    public void LargeGraphIsDeterministicAndDetectsCycle()
    {
        const int count = 10000;
        var engine = new ApplyEngine([]);
        var actions = Enumerable.Range(0, count).Select(Action).ToArray();
        var plan = engine.BuildPlan("load", actions.Reverse());
        Assert.Equal(count, plan.OrderedActions.Count);
        Assert.Equal(actions.Select(a => a.Id), plan.OrderedActions.Select(a => a.Id));
        actions[0] = actions[0] with { DependsOn = [actions[^1].Id] };
        Assert.Throws<InvalidDataException>(() => engine.BuildPlan("load", actions));
    }

    [Fact]
    public void ContractRejectsCapabilityAndOwnershipViolations()
    {
        var provider = new SampleProvider();
        ProviderContract.ValidateProvider(provider);
        ProviderContract.ValidateDiscovery(provider, new([], []));
        ProviderContract.ValidatePlan(provider, [Action(0)]);
        Assert.Throws<InvalidDataException>(() => ProviderContract.ValidatePlan(provider,
            [Action(0) with { SupportsRollback = true }]));
        Assert.Throws<InvalidDataException>(() => ProviderContract.ValidatePlan(provider,
            [Action(0), Action(0)]));
        Assert.Throws<InvalidDataException>(() => ProviderContract.ValidateProvider(
            new SampleProvider(ProviderCapabilities.Rollback)));
        Assert.Throws<InvalidDataException>(() => ProviderContract.ValidatePlan(
            new SampleProvider(ProviderCapabilities.Capture), [Action(0)]));
        Assert.Throws<InvalidDataException>(() => ProviderContract.ValidateDiscovery(provider,
            new([Action(0).Resource with { ProviderId = "foreign" }], [])));
    }

    [Fact]
    public async Task ReadinessDoesNotCreateStateAndDetectsWrongPathType()
    {
        var root = Path.Combine(Path.GetTempPath(), "winstate-readiness-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var home = Path.Combine(root, "home");
            await using var app = WinStateApplication.Create(home, root, quiet: true);
            var report = ReadinessAudit.Inspect(app.Options, app.RegisteredApplyProviders);
            Assert.True(report.Passed);
            Assert.True(report.HasWarnings);
            Assert.Equal(6, report.ExitCode);
            Assert.False(Directory.Exists(home));
            await File.WriteAllTextAsync(home, "not-a-directory");
            var invalid = ReadinessAudit.Inspect(app.Options, app.RegisteredApplyProviders);
            Assert.False(invalid.Passed);
            Assert.Equal(5, invalid.ExitCode);
            Assert.Equal("not-a-directory", await File.ReadAllTextAsync(home));
        }
        finally { Directory.Delete(root, true); }
    }

    // Минимальный in-memory пример контракта: не подключён к CLI и не выполняет системных операций.
    private sealed class SampleProvider(ProviderCapabilities capabilities = ProviderCapabilities.Capture | ProviderCapabilities.Apply)
        : IStateProvider
    {
        public string Id => "sample.provider";
        public string DisplayName => "Example";
        public ProviderCapabilities Capabilities => capabilities;
        public Task<ProviderDiscoveryResult> DiscoverAsync(ProviderContext context, CancellationToken cancellationToken)
            => Task.FromResult(new ProviderDiscoveryResult([], []));
        public Task<IReadOnlyCollection<PlannedAction>> PlanAsync(DesiredProviderState desiredState,
            CurrentProviderState currentState, PlanningContext context, CancellationToken cancellationToken)
            => Task.FromResult<IReadOnlyCollection<PlannedAction>>([]);
        public Task<ActionExecutionResult> ApplyAsync(PlannedAction action, ProviderExecutionContext context,
            CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<VerificationResult> VerifyAsync(PlannedAction action, ProviderExecutionContext context,
            CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
