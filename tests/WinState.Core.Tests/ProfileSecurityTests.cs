using WinState.Core.Profiles;
using Xunit;

namespace WinState.Core.Tests;

public sealed class ProfileSecurityTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"winstate-prof-security-{Guid.NewGuid():N}");
    private static readonly CancellationToken Token = CancellationToken.None;
    public ProfileSecurityTests() => Directory.CreateDirectory(_root);
    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string Write(string name, string text)
    {
        var path = Path.Combine(_root, name);
        File.WriteAllText(path, text);
        return path;
    }

    [Theory]
    [InlineData("api_token")]
    [InlineData("privateKey")]
    [InlineData("db-password")]
    public async Task RejectsSensitivePublicVariablesWithoutPrintingValue(string name)
    {
        var profile = Write("profile.yaml", "schemaVersion: 2\nmetadata: { name: Test }\n");
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => new ProfileEngine().LoadAsync(profile,
            new ProfileLoadOptions(new Dictionary<string, string> { [name] = "EXAMPLE_VALUE_MUST_NOT_LEAK" }), Token));
        Assert.DoesNotContain("EXAMPLE_VALUE_MUST_NOT_LEAK", error.Message);
    }

    [Fact]
    public async Task RejectsExplicitSecretEnvReferenceEvenWithInnocentName()
    {
        var profile = Write("profile.yaml", """
            schemaVersion: 2
            metadata: { name: Test }
            secrets: { external: 'env:ORDINARY_ENV' }
            environment:
              userPath:
                - path: '%ORDINARY_ENV%/bin'
            """);
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => new ProfileEngine().LoadAsync(profile,
            new ProfileLoadOptions(Environment: new Dictionary<string, string?> { ["ORDINARY_ENV"] = "DONT_LEAK" }), Token));
        Assert.DoesNotContain("DONT_LEAK", error.Message);
    }

    [Fact]
    public async Task RejectsSourceAndLockSymlinksOnUnix()
    {
        if (OperatingSystem.IsWindows()) return;
        var source = Write("other.yaml", "schemaVersion: 2\n");
        var root = Write("profile.yaml", "schemaVersion: 2\nmetadata: { name: Test }\nincludes: [linked.yaml]\n");
        File.CreateSymbolicLink(Path.Combine(_root, "linked.yaml"), source);
        await Assert.ThrowsAsync<IOException>(() => new ProfileEngine().LoadAsync(root, Token));

        root = Write("profile.yaml", """
            schemaVersion: 2
            metadata: { name: Test }
            workspace:
              files:
                - path: file.txt
                  source: linked.yaml
            """);
        await Assert.ThrowsAsync<IOException>(() => new ProfileEngine().LoadAsync(root, Token));

        root = Write("profile.yaml", "schemaVersion: 2\nmetadata: { name: Test }\n");
        var loaded = await new ProfileEngine().LoadAsync(root, Token);
        File.CreateSymbolicLink(root + ".lock.json", source);
        await Assert.ThrowsAsync<IOException>(() => ProfileLockFile.WriteAsync(loaded, Token));
        Assert.Equal("schemaVersion: 2\n", File.ReadAllText(source));
    }

    [Fact]
    public async Task RecognizablePrivateKeySourceIsRejectedWithoutMaterializingIt()
    {
        var content = "-----BEGIN PRIVATE KEY-----\nEXAMPLE_PRIVATE_VALUE\n-----END PRIVATE KEY-----";
        Write("private.txt", content);
        var root = Write("profile.yaml", """
            schemaVersion: 2
            metadata: { name: Test }
            workspace:
              files:
                - path: file.txt
                  source: private.txt
            """);
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => new ProfileEngine().LoadAsync(root, Token));
        Assert.DoesNotContain("EXAMPLE_PRIVATE_VALUE", error.Message);
        Assert.False(File.Exists(Path.Combine(_root, "file.txt")));
    }
}
