using WinState.Core.Profiles;
using Xunit;

namespace WinState.Core.Tests;

public sealed class ProfileEngineV2Tests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"winstate-v2-{Guid.NewGuid():N}");
    private readonly ProfileEngine _engine = new();
    private readonly CancellationToken _token = CancellationToken.None;

    public ProfileEngineV2Tests() => Directory.CreateDirectory(_root);

    [Fact]
    public async Task Load_selects_modules_and_overlays_and_resolves_nested_templates()
    {
        await Write("module.yaml", """
            environment:
              user: { MODE: module }
            workspace:
              files:
                - path: data.txt
                  content: module
            """);
        var path = await Write("root.yaml", """
            schemaVersion: 2
            metadata: { name: "{{title}}" }
            variables:
              mode: developer
              title: "WinState ${mode}"
            modules:
              - path: module.yaml
                when:
                  variables: { mode: developer }
              - path: missing.yaml
                when:
                  variables: { mode: skipped }
            environment:
              user: { MODE: root }
            overlays:
              - when:
                  variables: { mode: developer }
                apply:
                  environment:
                    user: { MODE: overlay }
                  workspace:
                    files:
                      - path: data.txt
                        content: "{{title}}"
            """);
        var loaded = await _engine.LoadAsync(path, _token);
        Assert.Equal("WinState developer", loaded.Profile.Metadata.Name);
        Assert.Equal("overlay", loaded.Profile.Environment.User["MODE"]);
        Assert.Equal(2, loaded.SourceFiles.Count);
        Assert.Equal("WinState developer", Assert.Single(loaded.Workspace!.Files).Content);
        var other = await _engine.LoadAsync(path, new ProfileLoadOptions(
            new Dictionary<string, string> { ["mode"] = "other" }), _token);
        Assert.Single(other.SourceFiles);
        Assert.Empty(other.Workspace!.Files);
        Assert.Equal("root", other.Profile.Environment.User["MODE"]);
    }

    [Fact]
    public async Task Lock_pins_source_and_public_variables_without_secret_values()
    {
        var source = await Write("template.txt", "{{label}}\n");
        var path = await Write("root.yaml", """
            schemaVersion: 2
            metadata: { name: Locked }
            variables: { label: stable }
            secrets: { api: "env:WINSTATE_TEST_API" }
            workspace:
              files:
                - path: output.txt
                  source: template.txt
                  template: true
            """);
        var first = new ProfileLoadOptions(Environment: new Dictionary<string, string?> { ["WINSTATE_TEST_API"] = "never-persist-this" });
        var loaded = await _engine.LoadAsync(path, first, _token);
        var lockPath = await ProfileLockFile.WriteAsync(loaded, _token);
        var json = await File.ReadAllTextAsync(lockPath);
        Assert.DoesNotContain("never-persist-this", json);
        Assert.Contains("WINSTATE_TEST_API", json);
        var rotated = first with { Environment = new Dictionary<string, string?> { ["WINSTATE_TEST_API"] = "rotated" } };
        await _engine.LoadAsync(path, rotated, _token);
        Assert.Equal(json, await File.ReadAllTextAsync(await ProfileLockFile.WriteAsync(
            await _engine.LoadAsync(path, rotated, _token), _token)));
        await Assert.ThrowsAsync<InvalidDataException>(() => _engine.LoadAsync(path,
            rotated with { Variables = new Dictionary<string, string> { ["label"] = "different" } }, _token));
        await File.WriteAllTextAsync(source, "changed");
        await Assert.ThrowsAsync<InvalidDataException>(() => _engine.LoadAsync(path, first, _token));
        Assert.Equal("stable\n", System.Text.Encoding.UTF8.GetString(Assert.Single(loaded.Workspace!.Files).SnapshotBytes!));
    }

    [Fact]
    public async Task Missing_secret_is_blocked_and_secret_materialization_is_rejected()
    {
        var path = await Write("root.yaml", """
            schemaVersion: 2
            metadata: { name: Ref }
            secrets: { token: "env:WINSTATE_TEST_MISSING" }
            """);
        var options = new ProfileLoadOptions(Environment: new Dictionary<string, string?>());
        await Assert.ThrowsAsync<InvalidDataException>(() => _engine.LoadAsync(path, options, _token));
        var loaded = await _engine.LoadAsync(path, options with { AllowMissingSecrets = true }, _token);
        Assert.False(Assert.Single(loaded.SourceGraph!.Secrets).Available);
        await Write("root.yaml", """
            schemaVersion: 2
            metadata: { name: Ref }
            environment:
              user: { API_TOKEN: "{{secret.token}}" }
            secrets: { token: "env:WINSTATE_TEST_MISSING" }
            """);
        await Assert.ThrowsAsync<InvalidDataException>(() => _engine.LoadAsync(path,
            options with { AllowMissingSecrets = true }, _token));
    }

    [Theory]
    [InlineData("variables: { a: '{{b}}', b: '{{a}}' }")]
    [InlineData("modules: [{ path: ../outside.yaml }]")]
    [InlineData("workspace: { unknown: [] }")]
    [InlineData("overlays: [{ apply: { variables: { a: b } } }]")]
    public async Task Invalid_v2_graph_is_rejected(string yaml)
    {
        var path = await Write("root.yaml", "schemaVersion: 2\nmetadata: { name: Invalid }\n" + yaml);
        await Assert.ThrowsAsync<InvalidDataException>(() => _engine.LoadAsync(path, _token));
    }

    private async Task<string> Write(string name, string content)
    {
        var path = Path.Combine(_root, name);
        await File.WriteAllTextAsync(path, content, _token);
        return path;
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);
}
