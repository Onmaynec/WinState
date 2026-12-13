using WinState.App;
using Xunit;

namespace WinState.Apply.Tests;

public sealed class FleetDashboardTests
{
    [Fact]
    public void SessionCapabilityAndLocalOriginAreRequired()
    {
        var secret = new string('a', 64);
        Assert.True(FleetDashboard.Authorized("Bearer " + secret, secret));
        Assert.False(FleetDashboard.Authorized(null, secret));
        Assert.False(FleetDashboard.Authorized("Bearer " + new string('b', 64), secret));
        Assert.False(FleetDashboard.Authorized("Bearer wrong", secret));
        Assert.True(FleetDashboard.IsLocalRequest("127.0.0.1:18872", null, 18872));
        Assert.True(FleetDashboard.IsLocalRequest("127.0.0.1:18872", "http://127.0.0.1:18872", 18872));
        Assert.False(FleetDashboard.IsLocalRequest("evil.example", null, 18872));
        Assert.False(FleetDashboard.IsLocalRequest("127.0.0.1:18872", "https://evil.example", 18872));
        Assert.False(FleetDashboard.IsLocalRequest("127.0.0.1:18872", "null", 18872));
    }
}
