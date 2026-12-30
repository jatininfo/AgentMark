using TradingAgent.Host.Services;
using Xunit;

namespace TradingAgent.UnitTests;

public sealed class ServiceVersionProviderTests
{
    [Fact]
    public void GetSnapshot_ReturnsAllBackendServicesWithIncrementalBuildNumber()
    {
        var now = new DateTime(2026, 12, 30, 8, 45, 0, DateTimeKind.Utc);
        var snapshot = ServiceVersionProvider.GetSnapshot("Production", now);

        Assert.Equal("AgentMark", snapshot.Application);
        Assert.Equal("Production", snapshot.Environment);
        Assert.Equal(now, snapshot.CheckedAtUtc);
        Assert.Equal(11, snapshot.Services.Count);
        Assert.True(int.TryParse(snapshot.BuildNumber, out var buildNum) && buildNum >= 1,
            $"Expected positive integer BuildNumber, got '{snapshot.BuildNumber}'.");

        Assert.All(snapshot.Services, svc =>
        {
            Assert.False(string.IsNullOrWhiteSpace(svc.Name));
            Assert.False(string.IsNullOrWhiteSpace(svc.Role));
            Assert.NotEqual("unknown", svc.Version);
            Assert.Equal(snapshot.BuildNumber, svc.BuildNumber);
        });
    }
}
