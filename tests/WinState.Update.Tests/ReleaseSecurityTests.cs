using System.IO.Compression;
using System.Text;
using System.Text.Json;
using WinState.Update;
using Xunit;

namespace WinState.Update.Tests;

public sealed class ReleaseSecurityTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "winstate-release-security-" + Guid.NewGuid().ToString("N"));
    private const string Commit = "a1234567890123456789012345678901234567890";
    private const string Version = "1.7.0";
    private const string Runtime = "win-x64";
    private const string ArchiveName = "WinState-1.7.0-win-x64.zip";
    private static readonly CancellationToken Token = CancellationToken.None;

    public ReleaseSecurityTests() => Directory.CreateDirectory(_root);
    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string PathIn(string name) => Path.Combine(_root, name);
    private static ReleaseAsset Asset(string name) =>
        new(name, 100, new Uri($"https://github.com/Onmaynec/WinState/releases/download/v{Version}/{name}"));
    private static ReleaseInfo Release(params ReleaseAsset[] assets) => new("v" + Version, SemanticVersion.Parse(Version),
        "Release", false, DateTimeOffset.UtcNow, new Uri("https://github.com/Onmaynec/WinState/releases/tag/v1.7.0"), assets)
        { SourceCommit = Commit };
    private static UpdateSettings Settings => new() { RuntimeIdentifier = Runtime };

    [Fact]
    public void ExactAssetSelectionRequiresOfficialRepoCommitNameSizeAndUrl()
    {
        var zip = Asset(ArchiveName);
        var checksum = Asset(ArchiveName + ".sha256");
        var release = Release(zip, checksum);
        Assert.Equal((zip, checksum), UpdateService.SelectAssets(release, Settings));
        Assert.Throws<InvalidDataException>(() => UpdateService.SelectAssets(release with { SourceCommit = "main" }, Settings));
        Assert.Throws<InvalidDataException>(() => UpdateService.SelectAssets(release, Settings with { Repository = "Other/WinState" }));
        Assert.Throws<InvalidDataException>(() => UpdateService.SelectAssets(Release(zip, zip, checksum), Settings));
        Assert.Throws<InvalidDataException>(() => UpdateService.SelectAssets(Release(zip, Asset("other.sha256")), Settings));
        Assert.Throws<InvalidDataException>(() => UpdateService.SelectAssets(Release(Asset("old-win-x64.zip"), checksum), Settings));
        Assert.Throws<InvalidDataException>(() => UpdateService.SelectAssets(Release(zip with { Size = ReleasePackage.MaxArchive + 1 }, checksum), Settings));
        Assert.Throws<InvalidDataException>(() => UpdateService.SelectAssets(Release(zip with { DownloadUrl = new Uri("https://example.test/" + ArchiveName) }, checksum), Settings));
    }

    [Theory]
    [InlineData("https://release-assets.githubusercontent.com/file?signature=abc", true)]
    [InlineData("http://github.com/file", false)]
    [InlineData("https://github.com.example.com/file", false)]
    [InlineData("https://github.com@evil.example/file", false)]
    [InlineData("https://github.com:123/file", false)]
    [InlineData("https://github.com/file", true)]
    public void RedirectHostsAreRestricted(string value, bool allowed)
        => Assert.Equal(allowed, UpdateService.IsAllowedDownloadUri(new Uri(value)));

    [Theory]
    [InlineData("1.2.3/../../other")]
    [InlineData("1.2.3.4")]
    [InlineData("1.02.3")]
    [InlineData("vv1.2.3")]
    [InlineData("1.2.3-alpha.01")]
    [InlineData("1.2.3-")]
    public void UnsafeOrInvalidVersionsAreRejected(string value)
        => Assert.False(SemanticVersion.TryParse(value, out _));

    [Fact]
    public void ChecksumBindsExactArchiveName()
    {
        var hash = new string('A', 64);
        Assert.Equal(hash.ToLowerInvariant(), ReleasePackage.ParseChecksum(hash + "  " + ArchiveName, ArchiveName));
        Assert.Throws<InvalidDataException>(() => ReleasePackage.ParseChecksum(hash + "  wrong.zip", ArchiveName));
        Assert.Throws<InvalidDataException>(() => ReleasePackage.ParseChecksum(hash, ArchiveName));
        Assert.Throws<InvalidDataException>(() => ReleasePackage.ParseChecksum(hash + " " + ArchiveName + "\n" + hash + " " + ArchiveName, ArchiveName));
    }

    [Fact]
    public void VerificationArgumentsPinRepositoryWorkflowRefCommitAndHostedRunner()
    {
        var artifact = PathIn("file with spaces.zip");
        var args = ReleaseProvenance.BuildArguments(artifact, Commit);
        Assert.Equal(artifact, args[2]);
        Assert.Contains("Onmaynec/WinState", args);
        Assert.Contains("Onmaynec/WinState/.github/workflows/release.yml", args);
        Assert.Contains("refs/heads/main", args);
        Assert.Contains("--source-digest", args);
        Assert.Contains(Commit, args);
        Assert.Contains("--deny-self-hosted-runners", args);
        Assert.Contains("https://slsa.dev/provenance/v1", args);
        Assert.Contains("github.com", args);
    }

    [Fact]
    public async Task ValidPackageAndPayloadHashesThenTamperingFails()
    {
        var zip = CreateZip();
        var destination = PathIn("payload");
        var files = await Extract(zip, destination);
        Assert.Equal(6, files.Count);
        await ReleasePackage.VerifyPayloadAsync(destination, files, Token);
        Directory.CreateDirectory(Path.Combine(destination, "extra"));
        await Assert.ThrowsAsync<InvalidDataException>(() => ReleasePackage.VerifyPayloadAsync(destination, files, Token));
        Directory.Delete(Path.Combine(destination, "extra"));
        File.WriteAllText(Path.Combine(destination, "winstate.exe"), "changed");
        await Assert.ThrowsAsync<InvalidDataException>(() => ReleasePackage.VerifyPayloadAsync(destination, files, Token));
    }

    [Theory]
    [InlineData("../outside.txt")]
    [InlineData("..\\outside.txt")]
    [InlineData("C:/absolute")]
    [InlineData("winstate.dll:stream")]
    [InlineData("NUL.txt")]
    [InlineData("COM¹.dll")]
    [InlineData("profiles/user.yaml")]
    [InlineData("cache/file")]
    [InlineData("WINSTATE.DLL")]
    [InlineData("winstate.dll/nested")]
    [InlineData("samples./bad.txt")]
    public async Task RejectsUnsafeArchiveBeforeWriting(string extra)
    {
        var zip = CreateZip(extra);
        await Assert.ThrowsAsync<InvalidDataException>(() => Extract(zip, PathIn("rejected")));
        Assert.False(Directory.Exists(PathIn("rejected")));
        Assert.False(File.Exists(PathIn("outside.txt")));
    }

    [Fact]
    public async Task RejectsLinksAndWrongMarkerAndArchiveHash()
    {
        var zip = CreateZip("link.txt", link: true);
        await Assert.ThrowsAsync<InvalidDataException>(() => Extract(zip, PathIn("rejected")));
        File.Delete(zip);
        zip = CreateZip(markerCommit: new string('b', 40));
        await Assert.ThrowsAsync<InvalidDataException>(() => Extract(zip, PathIn("rejected")));
        File.Delete(zip);
        zip = CreateZip();
        await Assert.ThrowsAsync<InvalidDataException>(() => ReleasePackage.ExtractAsync(zip, PathIn("rejected"),
            Version, Runtime, Commit, new string('0', 64), Token));
        Assert.False(Directory.Exists(PathIn("rejected")));
    }

    private async Task<IReadOnlyList<PayloadFile>> Extract(string zip, string destination) =>
        await ReleasePackage.ExtractAsync(zip, destination, Version, Runtime, Commit, await ReleasePackage.HashAsync(zip, Token), Token);

    private string CreateZip(string? extra = null, bool link = false, string markerCommit = Commit)
    {
        var path = PathIn("release.zip");
        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        void Add(string name, string content, bool isLink = false)
        {
            var entry = archive.CreateEntry(name);
            if (isLink) entry.ExternalAttributes = unchecked((int)0xA1FF0000);
            using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
            writer.Write(content);
        }
        Add("winstate.exe", "app");
        Add("winstate.dll", "library");
        Add("winstate.deps.json", "{}");
        Add("winstate.sbom.json", "{}");
        Add("samples/test.yaml", "metadata: { name: Test }");
        Add("winstate.release.json", JsonSerializer.Serialize(
            new ReleasePackageMarker(2, "WinState", Version, Runtime, ReleaseProvenance.Repository, markerCommit, false),
            new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        if (extra is not null) Add(extra, "test", link);
        return path;
    }
}
