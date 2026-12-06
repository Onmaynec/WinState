using WinState.App;
using WinState.Core.Profiles;
using WinState.Providers.EnvironmentVariables;
using WinState.Providers.Features;
using WinState.Providers.Packages;
using WinState.Providers.WindowsSettings;
using Xunit;

namespace WinState.Apply.Tests;

public sealed class CaptureWorkflowTests
{
    [Fact]
    public async Task ExportAsync_WritesValidProfileAndSkipsSensitiveVariables()
    {
        var root = Path.Combine(Path.GetTempPath(), $"winstate-capture-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        var output = Path.Combine(root, "snapshot.yaml");
        try
        {
            var environment = new InMemoryEnvironmentStore(
                new Dictionary<string, string?>
                {
                    ["EDITOR"] = "code",
                    ["MY_API_TOKEN"] = "must-not-leak"
                },
                new Dictionary<string, string?>
                {
                    ["DOTNET_ENVIRONMENT"] = "Production"
                },
                [@"C:\Users\demo\bin"],
                [@"C:\Program Files\Git\cmd"]);
            var workflow = new CaptureWorkflow(
                environment,
                new FakeWingetClient(),
                new FakeFeatureClient());

            var report = await workflow.ExportAsync(
                output,
                "Тестовый снимок",
                CancellationToken.None);

            Assert.True(File.Exists(report.ProfilePath));
            Assert.True(File.Exists(report.ManifestPath));
            Assert.Equal(1, report.Counts.SkippedSensitiveValues);
            var yaml = await File.ReadAllTextAsync(report.ProfilePath);
            Assert.Contains("EDITOR", yaml, StringComparison.Ordinal);
            Assert.DoesNotContain("must-not-leak", yaml, StringComparison.Ordinal);
            Assert.Contains("position: preserve", yaml, StringComparison.Ordinal);
            Assert.Contains("Git.Git", yaml, StringComparison.Ordinal);
            Assert.Contains("Microsoft-Windows-Subsystem-Linux", yaml, StringComparison.Ordinal);

            var loaded = await new ProfileEngine().LoadAsync(report.ProfilePath, CancellationToken.None);
            var validation = new ProfileValidator().Validate(loaded.Profile);
            Assert.True(validation.IsValid);
            Assert.Equal("Тестовый снимок", loaded.Profile.Metadata.Name);
            Assert.Single(loaded.Profile.Packages);
            Assert.Single(loaded.Profile.Features);
            Assert.All(
                loaded.Profile.Environment.UserPath.Concat(loaded.Profile.Environment.MachinePath),
                entry => Assert.Equal("preserve", entry.Position));
            Assert.Equal("code", loaded.Profile.Environment.User["EDITOR"]);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task ExportAsync_DropsAmbiguousWingetRows()
    {
        var root = Path.Combine(Path.GetTempPath(), $"winstate-capture-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            var workflow = new CaptureWorkflow(
                new InMemoryEnvironmentStore(),
                new AmbiguousWingetClient(),
                new FakeFeatureClient());
            var report = await workflow.ExportAsync(
                Path.Combine(root, "snapshot.yaml"),
                "Проверка WinGet",
                CancellationToken.None);
            var yaml = await File.ReadAllTextAsync(report.ProfilePath);

            Assert.Contains("Git.Git", yaml, StringComparison.Ordinal);
            Assert.DoesNotContain("19.4.1.0", yaml, StringComparison.Ordinal);
            Assert.DoesNotContain("ARP\\Machine", yaml, StringComparison.Ordinal);
            Assert.Contains(
                report.Diagnostics,
                diagnostic => diagnostic.Contains("неоднозначных строк", StringComparison.Ordinal));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task ExpandedCaptureExportsSettingsAndVerifiesWithoutOverwriting()
    {
        var root = Path.Combine(Path.GetTempPath(), "winstate-capture-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var output = Path.Combine(root, "snapshot.yaml");
        var token = CancellationToken.None;
        try
        {
            var environment = new InMemoryEnvironmentStore(new Dictionary<string, string?>
                { ["EDITOR"] = "code", ["TEMPLATE"] = "${unresolved}", ["WHITESPACE"] = " value " },
                new Dictionary<string, string?>(), [@"C:\Tools", "${secret:token}", "relative"], []);
            var workflow = new CaptureWorkflow(environment, new FakeWingetClient(), new FakeFeatureClient(), new FakeSettingsClient());
            var capture = await workflow.ExportAsync(output, "Settings", token, includeWindowsSettings: true);
            Assert.Equal(4, capture.Counts.WindowsSettings);
            Assert.Equal(4, capture.Counts.SkippedSensitiveValues);
            Assert.True(capture.IsComplete);
            var yaml = await File.ReadAllTextAsync(output);
            Assert.Contains("schemaVersion: 2", yaml, StringComparison.Ordinal);
            Assert.DoesNotContain("unresolved", yaml, StringComparison.Ordinal);
            Assert.DoesNotContain("secret:token", yaml, StringComparison.Ordinal);
            var loaded = await new ProfileEngine().LoadAsync(output, token);
            Assert.True(new ProfileValidator().Validate(loaded.Profile).IsValid);
            Assert.Equal(4, WindowsSettingsProfile.Load(loaded).Resources.Count);
            Assert.True((await CaptureIntegrity.VerifyAsync(output, token)).Matches);
            await Assert.ThrowsAsync<IOException>(() => workflow.ExportAsync(output, "Other", token));
            Assert.Equal(yaml, await File.ReadAllTextAsync(output));
            await File.AppendAllTextAsync(output, "# modified\n");
            Assert.False((await CaptureIntegrity.VerifyAsync(output, token)).Matches);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task VerifyAcceptsLegacyManifestAndRejectsUnsupportedSchema()
    {
        var root = Path.Combine(Path.GetTempPath(), "winstate-capture-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var path = Path.Combine(root, "old.yaml");
            await File.WriteAllTextAsync(path, "legacy");
            var sha = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(await File.ReadAllBytesAsync(path)));
            await File.WriteAllTextAsync(path + ".snapshot.json", System.Text.Json.JsonSerializer.Serialize(new { schemaVersion = 1, product = "WinState", sha256 = sha }));
            Assert.True((await CaptureIntegrity.VerifyAsync(path, CancellationToken.None)).Matches);
            await File.WriteAllTextAsync(path + ".snapshot.json", System.Text.Json.JsonSerializer.Serialize(new { schemaVersion = 3, product = "WinState", sha256 = sha }));
            await Assert.ThrowsAsync<InvalidDataException>(() => CaptureIntegrity.VerifyAsync(path, CancellationToken.None));
        }
        finally { Directory.Delete(root, true); }
    }

    private sealed class FakeSettingsClient : IWindowsSettingsClient
    {
        public bool IsSupported => true;
        public Task<WindowsSettingsCapture> CaptureAsync(CancellationToken token) => Task.FromResult(new WindowsSettingsCapture(
            [new(WindowsSettingsProfile.Power, "active", "381b4222-f694-41f0-9685-ff5bb260df2e"),
             new(WindowsSettingsProfile.Network, "e2e8cc5a-52a0-4b13-967f-2ad4b9718cf2/IPv4", "automatic"),
             new(WindowsSettingsProfile.Terminal, "capture-test", "cmd", "Consolas", 12),
             new(WindowsSettingsProfile.Font, "Consolas (TrueType)", "present")], []));
        public Task<WindowsSettingsInventory> GetInventoryAsync(CancellationToken token) => throw new NotSupportedException();
        public string GetTargetIdentity(WindowsSetting setting) => throw new NotSupportedException();
        public Task<string?> ReadAsync(WindowsSetting setting, CancellationToken token) => throw new NotSupportedException();
        public Task<bool> IsPowerSchemeAvailableAsync(string id, CancellationToken token) => throw new NotSupportedException();
        public Task WriteAsync(WindowsSetting setting, string? expected, string? desired, CancellationToken token) => throw new NotSupportedException();
    }

    private sealed class FakeWingetClient : IWingetClient
    {
        public bool IsSupported => true;

        public Task<IReadOnlyList<WingetInstalledPackage>> ListInstalledAsync(CancellationToken cancellationToken)
            => Task.FromResult<IReadOnlyList<WingetInstalledPackage>>(
                [new WingetInstalledPackage("Git.Git", "2.50.0", null, "winget")]);

        public Task<WingetInstalledPackage?> GetInstalledAsync(
            string id,
            string source,
            CancellationToken cancellationToken)
            => Task.FromResult<WingetInstalledPackage?>(null);

        public Task<WingetOperationResult> InstallAsync(
            WinState.Domain.Profiles.WingetPackageProfile package,
            CancellationToken cancellationToken)
            => throw new NotSupportedException();

        public Task<WingetOperationResult> UpgradeAsync(
            WinState.Domain.Profiles.WingetPackageProfile package,
            CancellationToken cancellationToken)
            => throw new NotSupportedException();

        public Task<WingetOperationResult> UninstallAsync(
            WinState.Domain.Profiles.WingetPackageProfile package,
            CancellationToken cancellationToken)
            => throw new NotSupportedException();
    }

    private sealed class AmbiguousWingetClient : IWingetClient
    {
        public bool IsSupported => true;

        public Task<IReadOnlyList<WingetInstalledPackage>> ListInstalledAsync(CancellationToken cancellationToken)
            => Task.FromResult<IReadOnlyList<WingetInstalledPackage>>(
            [
                new WingetInstalledPackage("Git.Git", "2.50.0", null, "winget"),
                new WingetInstalledPackage("19.4.1.0", "winget", null, "winget"),
                new WingetInstalledPackage("ARP\\Machine\\X64\\Mozilla Firefox", "152.0.5", null, "152.0.5"),
                new WingetInstalledPackage("py314_26.5.3-1", "winget", null, "py314_26.5.3-2 winget")
            ]);

        public Task<WingetInstalledPackage?> GetInstalledAsync(
            string id,
            string source,
            CancellationToken cancellationToken)
            => Task.FromResult<WingetInstalledPackage?>(null);

        public Task<WingetOperationResult> InstallAsync(
            WinState.Domain.Profiles.WingetPackageProfile package,
            CancellationToken cancellationToken)
            => throw new NotSupportedException();

        public Task<WingetOperationResult> UpgradeAsync(
            WinState.Domain.Profiles.WingetPackageProfile package,
            CancellationToken cancellationToken)
            => throw new NotSupportedException();

        public Task<WingetOperationResult> UninstallAsync(
            WinState.Domain.Profiles.WingetPackageProfile package,
            CancellationToken cancellationToken)
            => throw new NotSupportedException();
    }

    private sealed class FakeFeatureClient : IWindowsFeatureClient
    {
        public bool IsSupported => true;

        public Task<IReadOnlyList<WindowsFeatureState>> ListAsync(CancellationToken cancellationToken)
            => Task.FromResult<IReadOnlyList<WindowsFeatureState>>(
            [
                new WindowsFeatureState("Microsoft-Windows-Subsystem-Linux", true, "Enabled"),
                new WindowsFeatureState("TelnetClient", false, "Disabled")
            ]);

        public Task<WindowsFeatureState?> GetAsync(string name, CancellationToken cancellationToken)
            => Task.FromResult<WindowsFeatureState?>(null);

        public Task<WindowsFeatureOperationResult> EnableAsync(
            string name,
            bool includeParents,
            CancellationToken cancellationToken)
            => throw new NotSupportedException();

        public Task<WindowsFeatureOperationResult> DisableAsync(
            string name,
            CancellationToken cancellationToken)
            => throw new NotSupportedException();
    }
}
