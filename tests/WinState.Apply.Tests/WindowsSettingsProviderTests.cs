using System.Text.Json;
using WinState.App;
using WinState.Apply;
using WinState.Core.Profiles;
using WinState.Domain.Configuration;
using WinState.Domain.Planning;
using WinState.Domain.Providers;
using WinState.Domain.Resources;
using WinState.Providers.WindowsSettings;
using Xunit;

namespace WinState.Apply.Tests;

public sealed class WindowsSettingsProviderTests
{
    private const string OldScheme = "381b4222-f694-41f0-9685-ff5bb260df2e";
    private const string NewScheme = "a1841308-3541-4fab-bc81-f71556f20b4a";
    private const string Adapter = "d71f6494-02eb-49d5-8258-3120f252ef8b";
    private static readonly WindowsSetting Terminal = new("terminal", "dev", "powershell", "Cascadia Mono", 14);
    private static CancellationToken Token => CancellationToken.None;

    [Fact]
    public async Task ProfileV2ExpandsAndOverlaysWindowsSettings()
    {
        var root = Path.Combine(Path.GetTempPath(), $"winstate-settings-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            var path = Path.Combine(root, "profile.yaml");
            await File.WriteAllTextAsync(path, """
                schemaVersion: 2
                metadata:
                  name: Test
                variables:
                  face: Cascadia Mono
                windowsSettings:
                  power:
                    activeScheme: 381b4222-f694-41f0-9685-ff5bb260df2e
                  network:
                    - adapterId: d71f6494-02eb-49d5-8258-3120f252ef8b
                      family: IPv4
                      metric: automatic
                  terminal:
                    - id: dev
                      fontFace: "{{face}}"
                      fontSize: 12
                  fonts:
                    - name: Consolas (TrueType)
                overlays:
                  - apply:
                      windowsSettings:
                        terminal:
                          - id: dev
                            fontFace: "{{face}}"
                            fontSize: 14
                """);
            var loaded = await new ProfileEngine().LoadAsync(path, Token);
            var settings = WindowsSettingsProfile.Load(loaded).Resources.Select(WindowsSettingsProfile.FromResource).ToArray();
            Assert.Equal(4, settings.Length);
            Assert.Equal(Terminal, Assert.Single(settings, item => item.Kind == "terminal"));
            Assert.Contains(settings, item => item.Kind == "network" && item.Value == "automatic");
            var lockPath = await ProfileLockFile.WriteAsync(loaded, Token);
            Assert.True(File.Exists(lockPath));
            await File.AppendAllTextAsync(path, "\n# changed input");
            await Assert.ThrowsAsync<InvalidDataException>(() => new ProfileEngine().LoadAsync(path, Token));
        }
        finally { Directory.Delete(root, true); }
    }

    [Theory]
    [InlineData("network", "not-a-guid/IPv4", "10")]
    [InlineData("network", Adapter + "/IPv4", "0")]
    [InlineData("network", Adapter + "/IPv4", "10000")]
    [InlineData("network", Adapter + "/anything", "10")]
    [InlineData("network", Adapter + "/IPv6", "10; Get-Process")]
    [InlineData("power", "active", "invalid")]
    [InlineData("power", "wrong", OldScheme)]
    [InlineData("terminal", "../escape", "cmd")]
    [InlineData("terminal", "dev", "custom.exe")]
    public void InvalidSettingsCannotBeMapped(string kind, string key, string value)
    {
        Assert.Throws<InvalidDataException>(() => WindowsSettingsProfile.ToResource(new WindowsSetting(kind, key, value,
            kind == "terminal" ? "Consolas" : null, kind == "terminal" ? 12 : null)));
    }

    [Fact]
    public async Task PlanSetsCorrectRiskAndBlocksMissingFontOrScheme()
    {
        var client = new FakeClient();
        var provider = new WindowsSettingsProvider(client);
        var power = new WindowsSetting("power", "active", NewScheme);
        var network = new WindowsSetting("network", Adapter + "/IPv4", "automatic");
        var font = new WindowsSetting("font", "Consolas (TrueType)", "present");
        client.Set(power, OldScheme);
        client.Set(network, "10");
        var actions = await Plan(provider, power, network, Terminal, font);
        Assert.Equal(4, actions.Count);
        var powerAction = Assert.Single(actions, item => item.Resource.Identity == "power:active");
        Assert.Equal(RiskLevel.Medium, powerAction.Risk);
        Assert.True(powerAction.RequiresAdministrator);
        Assert.True(powerAction.SupportsRollback);
        var networkAction = Assert.Single(actions, item => item.Risk == RiskLevel.Critical);
        Assert.True(networkAction.RequiresAdministrator);
        Assert.True(networkAction.SupportsRollback);
        Assert.Equal(ActionType.Unsupported, Assert.Single(actions, item => item.Resource.ResourceType.EndsWith(".font", StringComparison.Ordinal)).Operation);
        var terminalAction = Assert.Single(actions, item => item.Operation == ActionType.Create);
        Assert.False(terminalAction.RequiresAdministrator);
        client.Available = false;
        Assert.Equal(ActionType.Unsupported, Assert.Single(await Plan(provider, power)).Operation);
        client.Set(font, "present");
        Assert.Empty(await Plan(provider, font));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReviewedCheckpointRollbackRejectsExternalChangeOrTargetChange(bool changeTarget)
    {
        var root = Path.Combine(Path.GetTempPath(), $"winstate-settings-rollback-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            var client = new FakeClient();
            var provider = new WindowsSettingsProvider(client);
            var setting = new WindowsSetting("network", Adapter + "/IPv6", "automatic");
            client.Set(setting, "20");
            var action = Assert.Single(await Plan(provider, setting));
            var context = new ProviderExecutionContext("txn", true, root);
            var checkpoint = await provider.PrepareRollbackAsync(action, context, Token);
            await provider.ValidateCheckpointAsync(action, checkpoint.BackupReference!, Token);
            Assert.Equal(ActionStatus.Succeeded, (await provider.ApplyAsync(action, context, Token)).Status);
            Assert.True((await provider.VerifyAsync(action, context, Token)).IsMatch);
            Assert.Empty(await Plan(provider, setting));
            var rollback = new RollbackAction(action.Id, provider.Id, checkpoint.BackupReference!);
            if (changeTarget)
            {
                client.Target = "foreign-machine";
                await Assert.ThrowsAsync<InvalidOperationException>(() => provider.RollbackAsync(rollback, context, Token));
                client.Target = "machine";
            }
            else
            {
                client.Set(setting, "55");
                Assert.False((await provider.RollbackAsync(rollback, context, Token)).Succeeded);
                Assert.Equal("55", await client.ReadAsync(setting, Token));
                client.Set(setting, "automatic");
            }
            Assert.True((await provider.RollbackAsync(rollback, context, Token)).Succeeded);
            Assert.Equal("20", await client.ReadAsync(setting, Token));
            Assert.True((await provider.RollbackAsync(rollback, context, Token)).Succeeded);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task StalePlanCannotWrite()
    {
        var client = new FakeClient();
        var provider = new WindowsSettingsProvider(client);
        var power = new WindowsSetting("power", "active", NewScheme);
        client.Set(power, OldScheme);
        var action = Assert.Single(await Plan(provider, power));
        client.Set(power, NewScheme);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            provider.ApplyAsync(action, new ProviderExecutionContext("test", true, Path.GetTempPath()), Token));
        Assert.Equal(0, client.Writes);
    }

    [Fact]
    public async Task TerminalFragmentCannotOverwriteAndRestoresAbsence()
    {
        var root = Path.Combine(Path.GetTempPath(), $"winstate-fragment-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            var client = new WindowsSettingsClient(root);
            var value = WindowsSettingsProfile.DesiredValue(Terminal);
            var path = Path.Combine(root, "winstate-dev.json");
            Assert.Null(await client.ReadAsync(Terminal, Token));
            await client.WriteAsync(Terminal, null, value, Token);
            using (var json = JsonDocument.Parse(await File.ReadAllTextAsync(path)))
            {
                var profile = json.RootElement.GetProperty("profiles")[0];
                Assert.Equal("WinState: dev", profile.GetProperty("name").GetString());
                Assert.Equal(14, profile.GetProperty("font").GetProperty("size").GetInt32());
                Assert.True(Guid.TryParse(profile.GetProperty("guid").GetString(), out _));
            }
            await File.WriteAllTextAsync(path, "external");
            await Assert.ThrowsAsync<InvalidOperationException>(() => client.WriteAsync(Terminal, value, null, Token));
            await Assert.ThrowsAsync<InvalidOperationException>(() => client.WriteAsync(Terminal, null, value, Token));
            Assert.Equal("external", await File.ReadAllTextAsync(path));
            await File.WriteAllBytesAsync(path, Convert.FromBase64String(value));
            await client.WriteAsync(Terminal, value, null, Token);
            Assert.False(File.Exists(path));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task TerminalActionWorksThroughTransactionEngine()
    {
        var root = Path.Combine(Path.GetTempPath(), $"winstate-settings-engine-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            var client = new FakeClient();
            var provider = new WindowsSettingsProvider(client);
            var engine = new ApplyEngine([new WindowsSettingsApplyExecutor(provider)]);
            var actions = await Plan(provider, Terminal);
            var result = await engine.ExecuteAsync(new ApplyEngineRequest("test", root, Path.Combine(root, "backups"), actions,
                new ApplyEngineOptions()), Token);
            Assert.True(result.Succeeded);
            Assert.True(result.Verified);
            Assert.Single(await engine.ListTransactionsAsync(Path.Combine(root, "backups"), Token));
            Assert.Empty(await Plan(provider, Terminal));
            var rollback = await engine.RollbackAsync(result.ManifestPath, Token);
            Assert.True(rollback.RolledBack);
            Assert.Null(await client.ReadAsync(Terminal, Token));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task UnsupportedPlatformDoesNotSilentlyIgnoreSettings()
    {
        if (OperatingSystem.IsWindows()) return;
        var root = Path.Combine(Path.GetTempPath(), $"winstate-settings-platform-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            var path = Path.Combine(root, "test.yaml");
            await File.WriteAllTextAsync(path, """
                schemaVersion: 2
                metadata: { name: Test }
                windowsSettings:
                  terminal:
                    - id: dev
                """);
            await using var application = WinStateApplication.Create(Path.Combine(root, "home"), root, quiet: true);
            var report = await application.PlanUnifiedApplyAsync(path, null, Token);
            Assert.False(report.IsSupported);
            Assert.Contains(report.Diagnostics, item => item.Code == "windows.settings.unsupported");
        }
        finally { Directory.Delete(root, true); }
    }

    private static Task<IReadOnlyCollection<PlannedAction>> Plan(WindowsSettingsProvider provider, params WindowsSetting[] settings)
        => provider.PlanAsync(new DesiredProviderState(settings.Select(WindowsSettingsProfile.ToResource).ToArray()),
            new CurrentProviderState([]), new PlanningContext(false, false, "test"), Token);

    private sealed class FakeClient : IWindowsSettingsClient
    {
        private readonly Dictionary<string, string?> _values = new();
        public bool IsSupported => true;
        public bool Available { get; set; } = true;
        public string Target { get; set; } = "machine";
        public int Writes { get; private set; }

        public string GetTargetIdentity(WindowsSetting setting) => Target;
        public void Set(WindowsSetting setting, string? value) => _values[WindowsSettingsProfile.Identity(setting)] = value;
        public Task<string?> ReadAsync(WindowsSetting setting, CancellationToken token)
            => Task.FromResult(_values.GetValueOrDefault(WindowsSettingsProfile.Identity(setting)));
        public Task<bool> IsPowerSchemeAvailableAsync(string id, CancellationToken token) => Task.FromResult(Available);
        public async Task WriteAsync(WindowsSetting setting, string? expected, string? desired, CancellationToken token)
        {
            if (await ReadAsync(setting, token) != expected) throw new InvalidOperationException("Stale.");
            Set(setting, desired);
            Writes++;
        }
        public Task<WindowsSettingsCapture> CaptureAsync(CancellationToken token) => Task.FromResult(new WindowsSettingsCapture([], []));
        public Task<WindowsSettingsInventory> GetInventoryAsync(CancellationToken token) =>
            Task.FromResult(new WindowsSettingsInventory(OldScheme, [OldScheme, NewScheme], [], [], ""));
    }
}
