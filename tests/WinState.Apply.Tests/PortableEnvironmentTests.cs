using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using WinState.App;
using WinState.Core.Profiles;
using Xunit;

namespace WinState.Apply.Tests;

public sealed class PortableEnvironmentTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "winstate-portable-" + Guid.NewGuid().ToString("N"));
    private static readonly CancellationToken Token = CancellationToken.None;

    public PortableEnvironmentTests() => Directory.CreateDirectory(_root);
    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string Write(string path, string content)
    {
        var full = Path.Combine(_root, path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content, new UTF8Encoding(false));
        return full;
    }

    private string PathIn(string path) => Path.Combine(_root, path);
    private string Basic() => Write("source/profile.yaml", "schemaVersion: 2\nmetadata: { name: Portable }\n");
    private static string Hash(string content) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(content))).ToLowerInvariant();

    [Fact]
    public async Task PackIncludesInactiveModulesAndOverlaysAndRelocatesWithoutLockOrMutation()
    {
        var profile = Write("source/profile.yaml", """
            schemaVersion: 2
            metadata: { name: Portable }
            variables: { edition: first }
            modules:
              - path: modules/first.yaml
                when: { variables: { edition: first } }
              - path: modules/second.yaml
                when: { variables: { edition: second } }
            overlays:
              - when: { variables: { edition: second } }
                apply:
                  workspace:
                    files:
                      - path: output/overlay.txt
                        source: assets/overlay.txt
            secrets: { token: 'env:WINSTATE_TEST_PORTABLE_SECRET' }
            """);
        Write("source/modules/first.yaml", """
            schemaVersion: 2
            workspace:
              files:
                - path: output/message.txt
                  source: assets/first.txt
            """);
        Write("source/modules/second.yaml", """
            schemaVersion: 2
            includes: [../shared.yaml]
            workspace:
              files:
                - path: output/message.txt
                  source: assets/second.txt
            """);
        Write("source/shared.yaml", "schemaVersion: 2\n");
        Write("source/assets/first.txt", "first");
        Write("source/assets/second.txt", "second");
        Write("source/assets/overlay.txt", "overlay");
        Write("source/profile.yaml.lock.json", "old machine lock");
        Write("source/not-referenced.txt", "private unrelated file");
        var zip = PathIn("transfer.zip");
        var manifest = await PortableBundle.PackAsync(profile, zip, Token);
        Assert.Equal(7, manifest.Files.Count);
        Assert.Equal("profile.yaml", manifest.RootProfile);
        Assert.DoesNotContain(manifest.Files, file => file.Path.Contains("lock.json", StringComparison.Ordinal));
        var verified = await PortableBundle.VerifyAsync(zip, Token);
        Assert.Equal(manifest.Files.ToArray(), verified.Files.ToArray());
        var destination = PathIn("new-machine");
        var movedProfile = await PortableBundle.UnpackAsync(zip, destination, Token);
        Assert.False(File.Exists(movedProfile + ".lock.json"));
        Assert.False(File.Exists(Path.Combine(destination, "not-referenced.txt")));
        Assert.False(Directory.Exists(Path.Combine(destination, "output")));
        var loaded = await new ProfileEngine().LoadAsync(movedProfile,
            new ProfileLoadOptions(new Dictionary<string, string> { ["edition"] = "second" }, AllowMissingSecrets: true), Token);
        var workspace = loaded.Workspace!;
        Assert.Equal(2, workspace.Files.Count);
        Assert.Contains(workspace.Files, file => Encoding.UTF8.GetString(file.SnapshotBytes!) == "second");
        Assert.All(workspace.Files, file => Assert.StartsWith(destination, file.Path));
        Assert.False(Directory.Exists(Path.Combine(destination, "output")));
        await Assert.ThrowsAsync<IOException>(() => PortableBundle.PackAsync(profile, zip, Token));
        await Assert.ThrowsAsync<IOException>(() => PortableBundle.UnpackAsync(zip, destination, Token));
        Assert.Equal("second", File.ReadAllText(Path.Combine(destination, "assets/second.txt")));
    }

    [Fact]
    public async Task LegacySchemaIncludesRemainLoadableAfterTransfer()
    {
        var profile = Write("legacy/root.yml", """
            schemaVersion: 1
            metadata: { name: Legacy }
            extends: [base.yml]
            """);
        Write("legacy/base.yml", "schemaVersion: 1\nenvironment: { user: { PORTABLE_TEST: value } }\n");
        var zip = PathIn("legacy.zip");
        var manifest = await PortableBundle.PackAsync(profile, zip, Token);
        Assert.Equal(2, manifest.Files.Count);
        var relocated = await PortableBundle.UnpackAsync(zip, PathIn("legacy-import"), Token);
        var loaded = await new ProfileEngine().LoadAsync(relocated, Token);
        Assert.Equal(1, loaded.Profile.SchemaVersion);
        Assert.Equal("value", loaded.Profile.Environment.User["PORTABLE_TEST"]);
    }

    [Theory]
    [InlineData("../outside.yaml")]
    [InlineData("/etc/profile.yaml")]
    [InlineData("C:/outside.yaml")]
    [InlineData("%TEMP%/profile.yaml")]
    [InlineData("{{module}}")]
    [InlineData("modules\\a.yaml")]
    [InlineData("CON.yaml")]
    [InlineData("modules/nul.yaml")]
    [InlineData("a:/b.yaml")]
    public async Task PackRejectsNonportableReferences(string reference)
    {
        var profile = Write("source/profile.yaml", "schemaVersion: 2\nmetadata: { name: Portable }\nincludes: ['" + reference + "']\n");
        await Assert.ThrowsAsync<InvalidDataException>(() => PortableBundle.PackAsync(profile, PathIn("bad.zip"), Token));
        Assert.False(File.Exists(PathIn("bad.zip")));
    }

    [Fact]
    public async Task PackRejectsCycleAndUnselectedMissingModule()
    {
        var profile = Write("source/profile.yaml", "schemaVersion: 2\nmodules: [{ path: profile.yaml }]\n");
        await Assert.ThrowsAsync<InvalidDataException>(() => PortableBundle.PackAsync(profile, PathIn("cycle.zip"), Token));
        Write("source/profile.yaml", "schemaVersion: 2\nmodules: [{ path: missing.yaml, when: { os: other } }]\n");
        await Assert.ThrowsAsync<FileNotFoundException>(() => PortableBundle.PackAsync(profile, PathIn("missing.zip"), Token));
        Assert.False(File.Exists(PathIn("missing.zip")));
    }

    [Fact]
    public async Task PackRejectsLinkOnUnix()
    {
        if (OperatingSystem.IsWindows()) return; // Windows symlink creation may require elevation.
        var profile = Write("source/profile.yaml", "schemaVersion: 2\nincludes: [linked.yaml]\n");
        var outside = Write("outside.yaml", "schemaVersion: 2\n");
        File.CreateSymbolicLink(PathIn("source/linked.yaml"), outside);
        await Assert.ThrowsAsync<IOException>(() => PortableBundle.PackAsync(profile, PathIn("link.zip"), Token));
        Assert.False(File.Exists(PathIn("link.zip")));
    }

    [Theory]
    [InlineData("../escape.txt")]
    [InlineData("profile/PROFILE.YAML")]
    [InlineData("profile/profile.yaml/child")]
    [InlineData("profile/evil:stream")]
    [InlineData("profile/extra.txt")]
    public async Task UnpackRejectsUnexpectedOrUnsafeZipEntry(string name)
    {
        var zip = PathIn("bad.zip");
        await PortableBundle.PackAsync(Basic(), zip, Token);
        using (var archive = ZipFile.Open(zip, ZipArchiveMode.Update))
            using (var writer = new StreamWriter(archive.CreateEntry(name).Open()))
                writer.Write("unsafe");
        await Assert.ThrowsAsync<InvalidDataException>(() => PortableBundle.UnpackAsync(zip, PathIn("new"), Token));
        Assert.False(Directory.Exists(PathIn("new")));
        Assert.False(File.Exists(PathIn("escape.txt")));
    }

    [Fact]
    public async Task VerifyRejectsZipLinkAndTamperedPayload()
    {
        var zip = PathIn("link.zip");
        var profile = Basic();
        await PortableBundle.PackAsync(profile, zip, Token);
        using (var archive = ZipFile.Open(zip, ZipArchiveMode.Update))
            archive.GetEntry("profile/profile.yaml")!.ExternalAttributes = unchecked((int)0xA1FF0000);
        await Assert.ThrowsAsync<InvalidDataException>(() => PortableBundle.VerifyAsync(zip, Token));
        var edited = PathIn("edited.zip");
        await PortableBundle.PackAsync(profile, edited, Token);
        using (var archive = ZipFile.Open(edited, ZipArchiveMode.Update))
        {
            archive.GetEntry("profile/profile.yaml")!.Delete();
            using var stream = archive.CreateEntry("profile/profile.yaml").Open();
            stream.Write(Encoding.UTF8.GetBytes(File.ReadAllText(profile).Replace("Portable", "Tampered", StringComparison.Ordinal)));
        }
        await Assert.ThrowsAsync<InvalidDataException>(() => PortableBundle.UnpackAsync(edited, PathIn("new"), Token));
        Assert.False(Directory.Exists(PathIn("new")));
    }

    [Fact]
    public async Task VerifyRejectsMissingDependencyEvenWhenAllHashesMatch()
    {
        var yaml = "schemaVersion: 2\nincludes: [missing.yaml]\n";
        var zip = PathIn("forged.zip");
        var manifest = new BundleManifest(1, "WinState", "profile.yaml",
            [new("profile.yaml", "yaml", Encoding.UTF8.GetByteCount(yaml), Hash(yaml))]);
        using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
        {
            using (var stream = archive.CreateEntry("manifest.json").Open())
                JsonSerializer.Serialize(stream, manifest, new JsonSerializerOptions(JsonSerializerDefaults.Web));
            using var writer = new StreamWriter(archive.CreateEntry("profile/profile.yaml").Open(), new UTF8Encoding(false));
            writer.Write(yaml);
        }
        await Assert.ThrowsAsync<InvalidDataException>(() => PortableBundle.VerifyAsync(zip, Token));
    }

    [Fact]
    public async Task CacheVerifiesDeduplicatesAndExportsWithoutOverwrite()
    {
        var source = Write("local.bin", "offline artifact");
        var hash = Hash("offline artifact");
        var home = PathIn("home");
        var cache = new OfflineCache(home);
        Assert.Empty(cache.List());
        Assert.False(Directory.Exists(home));
        Assert.Equal(hash, (await cache.AddAsync(source, hash.ToUpperInvariant(), Token)).Sha256);
        Assert.Equal(await cache.AddAsync(source, hash, Token), await cache.VerifyAsync(hash, Token));
        Assert.Single(cache.List());
        var output = PathIn("copy.bin");
        await cache.ExportAsync(hash, output, Token);
        Assert.Equal(File.ReadAllBytes(source), File.ReadAllBytes(output));
        await Assert.ThrowsAsync<IOException>(() => cache.ExportAsync(hash, output, Token));
        File.WriteAllText(source, "bad");
        await Assert.ThrowsAsync<InvalidDataException>(() => cache.AddAsync(source, hash, Token));
        var badHash = Hash("wrong");
        await Assert.ThrowsAsync<InvalidDataException>(() => cache.AddAsync(source, badHash, Token));
        Assert.Single(cache.List());
        Assert.Single(Directory.GetFiles(Path.Combine(home, "cache", "sha256")));
        File.WriteAllText(Path.Combine(home, "cache", "sha256", hash), "tampered");
        await Assert.ThrowsAsync<InvalidDataException>(() => cache.VerifyAsync(hash, Token));
        await Assert.ThrowsAsync<InvalidDataException>(() => cache.ExportAsync(hash, PathIn("tampered.bin"), Token));
        Assert.False(File.Exists(PathIn("tampered.bin")));
        await Assert.ThrowsAsync<ArgumentException>(() => cache.ExportAsync("../bad", PathIn("escape"), Token));
    }

    [Fact]
    public async Task CancellationDoesNotPublishBundleOrCache()
    {
        var profile = Basic();
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => PortableBundle.PackAsync(profile, PathIn("cancelled.zip"), cts.Token));
        Assert.False(File.Exists(PathIn("cancelled.zip")));
        var cache = new OfflineCache(PathIn("home"));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cache.AddAsync(profile, Hash(File.ReadAllText(profile)), cts.Token));
        Assert.Empty(cache.List());
    }
}
