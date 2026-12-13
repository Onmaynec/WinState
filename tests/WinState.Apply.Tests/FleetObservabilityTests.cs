using System.Text;
using WinState.App;
using Xunit;

namespace WinState.Apply.Tests;

public sealed class FleetObservabilityTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "winstate-observability-" + Guid.NewGuid().ToString("N"));
    private static readonly CancellationToken Ct = CancellationToken.None;
    private static readonly byte[] Policy = Encoding.UTF8.GetBytes("""{"schemaVersion":1,"maxDrift":0,"minResources":1,"allowedActions":["observe"]}""");
    private static readonly string Token = new('a', 64);
    public void Dispose() { if (Directory.Exists(_root)) Directory.Delete(_root, true); }

    [Fact]
    public async Task OverviewAndQueryRespectRevisionArchiveAndRevocation()
    {
        var store = new FleetStore(_root);
        await store.RegisterAsync("pc-1", Token, Policy, Ct);
        await store.RegisterAsync("pc-2", Token, Policy, Ct);
        var assignment = await store.GetAssignmentAsync("pc-1", Token, Ct);
        var report = new FleetSubmission(2, Guid.NewGuid().ToString("N"), assignment.PolicySha256, "violation", 0, 1, 0, 0);
        await store.AcceptAsync("pc-1", Token, report, Ct);
        await store.HeartbeatAsync("pc-1", Token, Ct);
        var overview = await store.OverviewAsync(3600, Ct);
        Assert.Equal(2, overview.Devices);
        Assert.Equal(1, overview.Recent);
        Assert.Equal(1, overview.Violation);
        Assert.Equal(1, overview.UnknownAssessment);
        Assert.Equal(1L, overview.ActiveReports);
        Assert.Single(await store.QueryAsync("pc-1", false, "violation", null, 1, Ct));
        Assert.Empty(await store.QueryAsync("pc-1", false, "compliant", null, 1, Ct));
        Assert.Empty(await store.QueryAsync("pc-1", false, "all", DateTimeOffset.UtcNow.AddHours(1), 1, Ct));
        await store.ArchiveAsync("pc-1", DateTimeOffset.UtcNow.AddHours(1), Ct);
        Assert.Empty(await store.QueryAsync("pc-1", false, "all", null, 10, Ct));
        Assert.Single(await store.QueryAsync("pc-1", true, "all", null, 10, Ct));
        Assert.Equal(2, (await store.OverviewAsync(3600, Ct)).UnknownAssessment);
        await store.RevokeAsync("pc-1", Ct);
        var next = await store.OverviewAsync(3600, Ct);
        Assert.Equal(1, next.Revoked);
        Assert.Equal(1L, next.ArchivedReports);
        var metrics = FleetObservability.Metrics(next);
        Assert.Contains("winstate_fleet_contact_devices{status=\"revoked\"} 1\n", metrics);
        Assert.DoesNotContain("pc-1", metrics);
        Assert.DoesNotContain(Token, metrics);
    }

    [Fact]
    public void FutureAndOldEvidenceNeverCountsAsFresh()
    {
        var now = DateTimeOffset.Parse("2026-01-01T00:00:00Z");
        var state = new FleetDeviceStatus("pc-1", 1, false, new string('a', 64), 1, 0)
        { LastHeartbeatAt = now.AddSeconds(-61) };
        var submission = new FleetSubmission(2, Guid.NewGuid().ToString("N"), state.PolicySha256, "compliant", 1, 0, 0, 0);
        var entry = new FleetJournalEntry(new(1, "pc-1", submission.ReportId, now.AddSeconds(-61)), submission);
        var old = FleetObservability.Classify(state, entry, now, 60);
        Assert.Equal("stale", old.Contact);
        Assert.Equal("unknown", old.Assessment);
        var future = FleetObservability.Classify(state with { LastHeartbeatAt = now.AddSeconds(1) },
            entry with { Receipt = entry.Receipt with { ReceivedAt = now.AddSeconds(1) } }, now, 60);
        Assert.Equal("unknown", future.Contact);
        Assert.Equal("unknown", future.Assessment);
        Assert.Equal("unknown", FleetObservability.Classify(state with { Revision = 2 },
            entry with { Receipt = entry.Receipt with { ReceivedAt = now } }, now, 60).Assessment);
    }

    [Fact]
    public async Task EmptyFleetDoesNotInventDevices()
    {
        var store = new FleetStore(_root);
        var result = await store.OverviewAsync(60, Ct);
        Assert.Equal(0, result.Devices);
        Assert.Empty(result.Observations);
        Assert.False(Directory.Exists(_root));
    }
}
