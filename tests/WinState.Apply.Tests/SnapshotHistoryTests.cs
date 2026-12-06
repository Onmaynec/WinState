using WinState.App;
using Xunit;

namespace WinState.Apply.Tests;

public sealed class SnapshotHistoryTests
{
    [Fact]
    public async Task HistoryCapturesWorkspaceAndComparesWithoutMutatingOrPersistingContent()
    {
        var root = Path.Combine(Path.GetTempPath(), "winstate-history-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var profile = Path.Combine(root, "profile.yaml");
        var home = Path.Combine(root, "home");
        var target = Path.Combine(root, "managed.txt");
        var token = CancellationToken.None;
        try
        {
            await File.WriteAllTextAsync(profile, """
                schemaVersion: 2
                metadata:
                  name: History
                workspace:
                  directories:
                    - path: sandbox
                  files:
                    - path: managed.txt
                      content: expected-private-content
                """);
            await using var app = WinStateApplication.Create(home, root, quiet: true);
            var before = await app.RecordSnapshotAsync(profile, null, token);
            Assert.True(before.IsComplete);
            Assert.Equal(2, before.Drift);
            Assert.False(File.Exists(target));
            Assert.False(Directory.Exists(Path.Combine(root, "sandbox")));
            Assert.Empty(await app.ListTransactionsAsync(token));
            await File.WriteAllTextAsync(target, "expected-private-content");
            var after = await app.RecordSnapshotAsync(profile, null, token);
            Assert.Equal(1, after.Matched);
            Assert.Equal(1, after.Drift);
            var comparisonPath = Path.Combine(root, "comparison.json");
            var compared = await app.CompareSnapshotsAsync(before.Id, after.Id, comparisonPath, token);
            Assert.True(compared.IsConclusive || compared.RuntimeVariablesMayDiffer);
            Assert.Equal(1, compared.Unchanged);
            Assert.Equal("resolved", Assert.Single(compared.Differences).Change);
            Assert.False(compared.ReferenceChanged);
            Assert.True(File.Exists(comparisonPath));
            Assert.Equal(2, (await app.ListSnapshotsAsync(token)).Count);
            Assert.Equal(before.Id, (await app.ReadSnapshotAsync(before.Id, token)).Id);
            foreach (var path in Directory.GetFiles(Path.Combine(home, "snapshots", "history")))
                Assert.DoesNotContain("expected-private-content", await File.ReadAllTextAsync(path), StringComparison.Ordinal);
            Assert.Equal("expected-private-content", await File.ReadAllTextAsync(target));
            await Assert.ThrowsAsync<IOException>(() => app.CompareSnapshotsAsync(before.Id, after.Id, comparisonPath, token));
            await Assert.ThrowsAsync<ArgumentException>(() => app.ReadSnapshotAsync("../profile", token));

            var historyPath = Path.Combine(home, "snapshots", "history", before.Id + ".json");
            var text = await File.ReadAllTextAsync(historyPath);
            await File.WriteAllTextAsync(historyPath, text.Replace("\"drift\"", "\"matched\"", StringComparison.Ordinal));
            await Assert.ThrowsAsync<InvalidDataException>(() => app.ReadSnapshotAsync(before.Id, token));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task BlockedWorkspaceIsNotReportedAsMatchedOrResolved()
    {
        var root = Path.Combine(Path.GetTempPath(), "winstate-history-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var profile = Path.Combine(root, "profile.yaml");
            var file = Path.Combine(root, "external.txt");
            await File.WriteAllTextAsync(file, "private-existing-content");
            Directory.CreateDirectory(Path.Combine(root, "foreign-directory"));
            await File.WriteAllTextAsync(profile, """
                schemaVersion: 2
                metadata:
                  name: History
                workspace:
                  directories:
                    - path: foreign-directory
                      state: absent
                  files:
                    - path: external.txt
                      state: absent
                """);
            await using var app = WinStateApplication.Create(Path.Combine(root, "home"), root, quiet: true);
            var before = await app.RecordSnapshotAsync(profile, null, CancellationToken.None);
            Assert.False(before.IsComplete);
            Assert.Equal(2, before.Blocked);
            Assert.All(before.Resources, item => Assert.Equal(ResourceObservation.Blocked, item.Status));
            var drift = await app.CheckDriftAsync(profile, null, null, CancellationToken.None);
            Assert.False(drift.IsSupported);
            Assert.True(drift.HasDrift);
            Assert.Equal("incomplete", drift.Status);
            Assert.Equal(2, drift.BlockedResources);
            Assert.Equal("private-existing-content", await File.ReadAllTextAsync(file));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task UnsupportedWindowsProvidersAreUnknownOnNonWindows()
    {
        if (OperatingSystem.IsWindows()) return;
        var root = Path.Combine(Path.GetTempPath(), "winstate-history-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var profile = Path.Combine(root, "profile.yaml");
            await File.WriteAllTextAsync(profile, """
                schemaVersion: 2
                metadata:
                  name: History
                environment:
                  user:
                    DEMO: present
                packages:
                  - id: Git.Git
                    version: '2.50.0'
                features:
                  - name: TelnetClient
                    state: disabled
                registry:
                  - hive: HKCU
                    path: Software\WinState\Tests
                    name: Demo
                    value: demo
                services:
                  - name: Spooler
                    state: running
                startup:
                  - name: WinState.Sample
                    state: absent
                tasks:
                  - name: WinState-Sample
                    state: absent
                windowsSettings:
                  power:
                    activeScheme: 381b4222-f694-41f0-9685-ff5bb260df2e
                """);
            await using var app = WinStateApplication.Create(Path.Combine(root, "home"), root, quiet: true);
            var record = await app.RecordSnapshotAsync(profile, null, CancellationToken.None);
            Assert.False(record.IsComplete);
            Assert.Equal(8, record.Unknown);
            Assert.All(record.Resources, item => Assert.Equal(ResourceObservation.Unknown, item.Status));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void ComparisonRejectsDifferentProfilesAndDistinguishesUnavailableFromResolved()
    {
        var id = new string('a', 64);
        var resource = new ResourceObservation(id, "workspace", "files.managed", "file", ResourceObservation.Drift, "Modify", "Low");
        var first = new SnapshotRecord(1, Guid.NewGuid().ToString("N"), DateTimeOffset.UtcNow, "1.5.0", "test",
            id, id, false, true, [resource]);
        var next = first with { Id = Guid.NewGuid().ToString("N"), IsComplete = false,
            Resources = [resource with { Status = ResourceObservation.Unknown, Operation = null, Risk = null }] };
        var comparison = SnapshotHistory.Compare(first, next);
        Assert.False(comparison.IsConclusive);
        Assert.Equal("unknown", Assert.Single(comparison.Differences).Change);
        Assert.Throws<InvalidDataException>(() => SnapshotHistory.Compare(first, next with { ProfileKey = new string('b', 64) }));
        var changed = SnapshotHistory.Compare(first, first with { ReferenceSha256 = new string('c', 64) });
        Assert.True(changed.ReferenceChanged);
        Assert.False(changed.IsConclusive);
    }
}
