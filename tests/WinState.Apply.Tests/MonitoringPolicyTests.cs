using System.Text;
using WinState.App;
using Xunit;

namespace WinState.Apply.Tests;

public sealed class MonitoringPolicyTests
{
    private const string Strict = """{"schemaVersion":1,"maxDrift":0,"minResources":1,"allowedActions":["observe"]}""";
    private static MonitoringPolicy Parse(string json) => MonitoringPolicy.Parse(Encoding.UTF8.GetBytes(json));
    private static ResourceObservation Resource(string status) => new("id", "workspace", "file", "file", status, null, null);

    [Theory]
    [InlineData("matched", "compliant", 0)]
    [InlineData("drift", "violation", 10)]
    [InlineData("blocked", "incomplete", 6)]
    [InlineData("unknown", "incomplete", 6)]
    [InlineData("future", "incomplete", 6)]
    public void StatusIsFailClosed(string input, string expected, int code)
    {
        var result = Parse(Strict).Evaluate(true, true, [Resource(input)], DateTimeOffset.UtcNow);
        Assert.Equal(expected, result.Status);
        Assert.Equal(code, result.ExitCode);
    }

    [Fact]
    public void InvalidIncompleteAndEmptyCannotPass()
    {
        var policy = Parse(Strict);
        Assert.Equal(3, policy.Evaluate(false, true, [Resource("matched")], DateTimeOffset.UtcNow).ExitCode);
        Assert.Equal(6, policy.Evaluate(true, false, [Resource("matched")], DateTimeOffset.UtcNow).ExitCode);
        Assert.Equal(6, policy.Evaluate(true, true, [], DateTimeOffset.UtcNow).ExitCode);
        Assert.Equal(0, Parse(Strict.Replace("\"maxDrift\":0", "\"maxDrift\":1", StringComparison.Ordinal))
            .Evaluate(true, true, [Resource("drift")], DateTimeOffset.UtcNow).ExitCode);
    }

    [Theory]
    [InlineData("""{"schemaVersion":2,"maxDrift":0,"minResources":1,"allowedActions":["observe"]}""")]
    [InlineData("""{"schemaVersion":1,"maxDrift":-1,"minResources":1,"allowedActions":["observe"]}""")]
    [InlineData("""{"schemaVersion":1,"maxDrift":0,"minResources":0,"allowedActions":["observe"]}""")]
    [InlineData("""{"schemaVersion":1,"maxDrift":0,"minResources":1,"allowedActions":["observe","apply"]}""")]
    [InlineData("""{"schemaVersion":1,"maxDrift":0,"minResources":1,"allowedActions":["snapshot"]}""")]
    [InlineData("""{"schemaVersion":1,"maxDrift":0,"minResources":1,"allowedActions":["observe","observe"]}""")]
    [InlineData("""{"schemaVersion":1,"maxDrift":0,"maxDrift":2,"minResources":1,"allowedActions":["observe"]}""")]
    [InlineData("""{"schemaVersion":1,"maxDrift":0,"minResources":1,"allowedActions":["observe"],"command":"apply"}""")]
    [InlineData("""{"schemaVersion":1,"maxDrift":0,"minResources":1}""")]
    public void RejectsUnsupportedPolicy(string json) => Assert.Throws<InvalidDataException>(() => Parse(json));

    [Fact]
    public async Task CheckIsReadOnlyAndSnapshotRequiresPermission()
    {
        var root = Path.Combine(Path.GetTempPath(), "winstate-policy-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var home = Path.Combine(root, "home");
            var profile = Path.Combine(root, "profile.yaml");
            var target = Path.Combine(root, "managed.txt");
            await File.WriteAllTextAsync(profile, """
                schemaVersion: 2
                metadata:
                  name: Policy
                workspace:
                  files:
                    - path: managed.txt
                      content: expected-content
                """);
            await using var app = WinStateApplication.Create(home, root, quiet: true);
            var policy = Parse(Strict);
            var before = await policy.CheckAsync(app, profile, null, false, CancellationToken.None);
            Assert.Equal(10, before.ExitCode);
            Assert.False(File.Exists(target));
            Assert.Empty(await app.ListSnapshotsAsync(CancellationToken.None));
            await Assert.ThrowsAsync<InvalidOperationException>(() => policy.CheckAsync(app, profile, null, true, CancellationToken.None));
            await File.WriteAllTextAsync(target, "expected-content");
            Assert.Equal(0, (await policy.CheckAsync(app, profile, null, false, CancellationToken.None)).ExitCode);
            var withSnapshot = Parse(Strict.Replace("\"observe\"", "\"observe\",\"snapshot\"", StringComparison.Ordinal));
            var saved = await withSnapshot.CheckAsync(app, profile, null, true, CancellationToken.None);
            Assert.NotNull(saved.SnapshotId);
            Assert.Single(await app.ListSnapshotsAsync(CancellationToken.None));
            Assert.Empty(await app.ListTransactionsAsync(CancellationToken.None));
            Assert.Equal("expected-content", await File.ReadAllTextAsync(target));
        }
        finally { Directory.Delete(root, true); }
    }
}
