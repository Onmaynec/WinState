using System.Text;
using WinState.App;
using Xunit;

namespace WinState.Apply.Tests;

public sealed class FleetTests
{
    private static byte[] Policy => Encoding.UTF8.GetBytes("""{"schemaVersion":1,"maxDrift":0,"minResources":1,"allowedActions":["observe"]}""");
    private static readonly string Token = new('a', 64);
    private static readonly string Other = new('b', 64);

    [Fact]
    public async Task AuthenticatedAssignmentJournalAndReplay()
    {
        var root = Path.Combine(Path.GetTempPath(), "winstate-fleet-" + Guid.NewGuid().ToString("N"));
        var store = new FleetStore(root);
        var ct = CancellationToken.None;
        try
        {
            await store.RegisterAsync("pc-1", Token, Policy, ct);
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => store.GetAssignmentAsync("pc-1", Other, ct));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => store.GetAssignmentAsync("unknown", Token, ct));
            await Assert.ThrowsAsync<ArgumentException>(() => store.RegisterAsync("../escape", Token, Policy, ct));
            await Assert.ThrowsAsync<IOException>(() => store.RegisterAsync("pc-1", Other, Policy, ct));
            var assignment = await store.GetAssignmentAsync("pc-1", Token, ct);
            FleetStore.ValidateAssignment(assignment, "pc-1");
            Assert.Throws<InvalidDataException>(() => FleetStore.ValidateAssignment(assignment with { Policy = [1, 2] }, "pc-1"));
            var report = new FleetSubmission(1, Guid.NewGuid().ToString("N"), assignment.PolicySha256, "compliant", 1, 0, 0, 0);
            await Assert.ThrowsAsync<InvalidDataException>(() => store.AcceptAsync("pc-1", Token, report with { Drift = 1 }, ct));
            await Assert.ThrowsAsync<InvalidDataException>(() => store.AcceptAsync("pc-1", Token, report with { PolicySha256 = "invalid" }, ct));
            var receipt = await store.AcceptAsync("pc-1", Token, report, ct);
            Assert.Equal(report.ReportId, receipt.ReportId);
            await Assert.ThrowsAsync<IOException>(() => store.AcceptAsync("pc-1", Token, report, ct));
            var item = Assert.Single(await new FleetStore(root).ListAsync("pc-1", ct));
            Assert.Equal(report, item.Submission);
            var registration = await File.ReadAllTextAsync(Path.Combine(root, "device-pc-1", "registration.json"), ct);
            Assert.DoesNotContain(Token, registration, StringComparison.OrdinalIgnoreCase);
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }
}
