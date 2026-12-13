using System.Text;
using System.Text.Json;
using WinState.App;
using Xunit;

namespace WinState.Apply.Tests;

public sealed class FleetDeploymentTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "winstate-deployment-" + Guid.NewGuid().ToString("N"));
    private static readonly CancellationToken Ct = CancellationToken.None;
    public void Dispose() { if (Directory.Exists(_root)) Directory.Delete(_root, true); }
    private AgentDeployment Config() => new(1, "http://127.0.0.1:18871/", "pc-1",
        Path.Combine(_root, "profile.yaml"), 10, 1);

    [Fact]
    public async Task ConfigRoundTripDoesNotOverwriteAndRejectsUnexpectedFields()
    {
        Directory.CreateDirectory(_root);
        var config = Config();
        await File.WriteAllTextAsync(config.Profile, "schemaVersion: 2", Ct);
        var path = Path.Combine(_root, "agent.json");
        await FleetDeployment.CreateAsync(path, config, Ct);
        Assert.Equal(config, await FleetDeployment.ReadAsync(path, Ct));
        await Assert.ThrowsAsync<IOException>(() => FleetDeployment.CreateAsync(path, config, Ct));
        var json = JsonSerializer.Serialize(config, FleetStore.Json);
        Assert.Throws<InvalidDataException>(() => FleetDeployment.Parse(Encoding.UTF8.GetBytes(json[..^1] + ",\"token\":\"secret\"}")));
        Assert.Throws<InvalidDataException>(() => FleetDeployment.Parse(Encoding.UTF8.GetBytes(json[..^1] + ",\"runs\":2}")));
        Assert.Throws<InvalidDataException>(() => FleetDeployment.Parse(new byte[FleetDeployment.MaxConfigBytes + 1]));
    }

    [Fact]
    public void RejectsUnsafeOriginsAndInvalidSchedules()
    {
        var config = Config();
        Assert.Throws<ArgumentException>(() => FleetDeployment.Validate(config with { Origin = "http://example.org/" }));
        Assert.Throws<ArgumentException>(() => FleetDeployment.Validate(config with { Origin = "https://user:password@example.org/" }));
        Assert.Throws<ArgumentException>(() => FleetDeployment.Validate(config with { Origin = "https://example.org/api" }));
        Assert.Throws<InvalidDataException>(() => FleetDeployment.Validate(config with { Profile = "relative.yaml" }));
        Assert.Throws<InvalidDataException>(() => FleetDeployment.Validate(config with { Runs = 0 }));
        Assert.Throws<InvalidDataException>(() => FleetDeployment.Validate(config with { IntervalSeconds = 1 }));
        Assert.Throws<InvalidDataException>(() => FleetDeployment.Validate(config with { DeviceId = "../escape" }));
    }
}
