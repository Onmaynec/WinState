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
    public async Task LifecycleRejectsOldTokensAndStaleRevisionsAndPreservesReplayProtection()
    {
        var root = Path.Combine(Path.GetTempPath(), "winstate-lifecycle-" + Guid.NewGuid().ToString("N"));
        var store = new FleetStore(root);
        var ct = CancellationToken.None;
        try
        {
            await store.RegisterAsync("pc-1", Token, Policy, ct);
            var assignment = await store.GetAssignmentAsync("pc-1", Token, ct);
            var report = new FleetSubmission(2, Guid.NewGuid().ToString("N"), assignment.PolicySha256,
                "compliant", 1, 0, 0, 0) { Revision = assignment.Revision };
            await store.AcceptAsync("pc-1", Token, report, ct);
            await store.AssignAsync("pc-1", Policy, ct);
            await Assert.ThrowsAsync<InvalidDataException>(() => store.AcceptAsync("pc-1", Token,
                report with { ReportId = Guid.NewGuid().ToString("N") }, ct));
            await store.RevokeAsync("pc-1", ct);
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => store.GetAssignmentAsync("pc-1", Token, ct));
            Assert.True((await store.StatusAsync("pc-1", ct)).Revoked);
            await Assert.ThrowsAsync<InvalidOperationException>(() => store.RotateAsync("pc-1", Token, ct));
            await store.RotateAsync("pc-1", Other, ct);
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => store.GetAssignmentAsync("pc-1", Token, ct));
            var next = await store.GetAssignmentAsync("pc-1", Other, ct);
            Assert.Equal(4L, next.Revision);
            Assert.Equal(1, await store.ArchiveAsync("pc-1", DateTimeOffset.UtcNow.AddMinutes(1), ct));
            Assert.Empty(await store.ListAsync("pc-1", ct));
            Assert.Single(await store.ListAsync("pc-1", ct, archived: true));
            await Assert.ThrowsAsync<IOException>(() => store.AcceptAsync("pc-1", Other,
                report with { Revision = next.Revision }, ct));
            var status = Assert.Single(await new FleetStore(root).DevicesAsync(ct));
            Assert.False(status.Revoked);
            Assert.Equal(1, status.ArchivedReports);
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [Fact]
    public async Task LegacyRegistrationCanBeReadAndUpgraded()
    {
        var root = Path.Combine(Path.GetTempPath(), "winstate-fleet-migration-" + Guid.NewGuid().ToString("N"));
        var directory = Path.Combine(root, "device-old");
        Directory.CreateDirectory(directory);
        try
        {
            var digest = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Convert.FromHexString(Token)));
            var policySha = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Policy)).ToLowerInvariant();
            var legacy = new { tokenSha256 = digest, assignment = new { schemaVersion = 1, deviceId = "old",
                policySha256 = policySha, policy = Policy } };
            await File.WriteAllTextAsync(Path.Combine(directory, "registration.json"),
                System.Text.Json.JsonSerializer.Serialize(legacy));
            var store = new FleetStore(root);
            var assignment = await store.GetAssignmentAsync("old", Token, CancellationToken.None);
            Assert.Equal(2, assignment.SchemaVersion);
            Assert.Equal(1L, assignment.Revision);
            await store.AssignAsync("old", Policy, CancellationToken.None);
            Assert.Equal(2L, (await store.StatusAsync("old", CancellationToken.None)).Revision);
        }
        finally { Directory.Delete(root, true); }
    }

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
            var report = new FleetSubmission(2, Guid.NewGuid().ToString("N"), assignment.PolicySha256, "compliant", 1, 0, 0, 0);
            await Assert.ThrowsAsync<InvalidDataException>(() => store.AcceptAsync("pc-1", Token, report with { Drift = 1 }, ct));
            await Assert.ThrowsAsync<InvalidDataException>(() => store.AcceptAsync("pc-1", Token, report with { PolicySha256 = "invalid" }, ct));
            var receipt = await store.AcceptAsync("pc-1", Token, report, ct);
            Assert.Equal(report.ReportId, receipt.ReportId);
            Assert.Equal(receipt, await store.AcceptAsync("pc-1", Token, report, ct));
            await Assert.ThrowsAsync<IOException>(() => store.AcceptAsync("pc-1", Token, report with { Matched = 2 }, ct));
            var heartbeat = await store.HeartbeatAsync("pc-1", Token, ct);
            Assert.Equal(heartbeat.ReceivedAt, (await store.StatusAsync("pc-1", ct)).LastHeartbeatAt);
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => store.HeartbeatAsync("pc-1", Other, ct));
            var item = Assert.Single(await new FleetStore(root).ListAsync("pc-1", ct));
            Assert.Equal(report, item.Submission);
            var registration = await File.ReadAllTextAsync(Path.Combine(root, "device-pc-1", "registration.json"), ct);
            Assert.DoesNotContain(Token, registration, StringComparison.OrdinalIgnoreCase);
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }
}
