using WinState.App;
using Xunit;

namespace WinState.Apply.Tests;

public sealed class AgentOperationsTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "winstate-agent-" + Guid.NewGuid().ToString("N"));
    private static readonly CancellationToken Ct = CancellationToken.None;
    private static readonly Uri Origin = new("http://127.0.0.1:18871/");
    private static readonly byte[] Policy = System.Text.Encoding.UTF8.GetBytes(
        """{"schemaVersion":1,"maxDrift":0,"minResources":1,"allowedActions":["observe"]}""");
    private static readonly string Digest = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Policy)).ToLowerInvariant();
    private static FleetSubmission Report() => new(2, Guid.NewGuid().ToString("N"), Digest, "compliant", 1, 0, 0, 0);
    public void Dispose() { if (Directory.Exists(_root)) Directory.Delete(_root, true); }

    [Fact]
    public async Task DurableOutboxDoesNotOverwriteAndRequiresMatchingReceipt()
    {
        var report = Report();
        using (var queue = new AgentOutbox(_root, Origin, "pc-1"))
        {
            await queue.EnqueueAsync(report, Ct);
            await Assert.ThrowsAsync<IOException>(() => queue.EnqueueAsync(Report(), Ct));
        }
        using (var other = new AgentOutbox(_root, Origin, "pc-2"))
            Assert.False(other.Status().Pending);
        using var reopened = new AgentOutbox(_root, Origin, "pc-1");
        Assert.Equal(report, await reopened.ReadAsync(Ct));
        await Assert.ThrowsAsync<InvalidDataException>(() => reopened.AcknowledgeAsync(new(1, "pc-2", report.ReportId, DateTimeOffset.UtcNow), Ct));
        Assert.True(reopened.Status().Pending);
        await reopened.AcknowledgeAsync(new(1, "pc-1", report.ReportId, DateTimeOffset.UtcNow), Ct);
        Assert.False(reopened.Status().Pending);
    }

    [Fact]
    public async Task StaleReportsAreRetainedAndServerRollbackIsRejected()
    {
        using var queue = new AgentOutbox(_root, Origin, "pc-1");
        await queue.EnqueueAsync(Report() with { Revision = 2 }, Ct);
        var assignment = new FleetAssignment(2, "pc-1", Digest, Policy);
        await Assert.ThrowsAsync<InvalidDataException>(() => queue.RetireStaleAsync(assignment, Ct));
        Assert.False(await queue.RetireStaleAsync(assignment with { Revision = 2 }, Ct));
        Assert.True(await queue.RetireStaleAsync(assignment with { Revision = 3 }, Ct));
        Assert.False(queue.Status().Pending);
        Assert.Equal(1, queue.Status().Retired);
    }
}
