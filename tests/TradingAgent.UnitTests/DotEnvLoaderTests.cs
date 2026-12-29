using TradingAgent.Host.Services;
using Xunit;

namespace TradingAgent.UnitTests;

public sealed class DotEnvLoaderTests
{
    [Fact]
    public void ParseLines_HandlesCommentsQuotesExportAndInlineComments()
    {
        var lines = new[]
        {
            "# full line comment",
            "",
            "EXECUTION_MODE=PAPER   # default safe mode",
            "export DHAN_CLIENT_ID=\"123456\"",
            "TELEGRAM_SECRET_TOKEN='my_secret_#1'",
            "EMPTY_KEY=",
            "MALFORMED_LINE"
        };

        var parsed = DotEnvLoader.ParseLines(lines);

        Assert.Equal("PAPER", parsed["EXECUTION_MODE"]);
        Assert.Equal("123456", parsed["DHAN_CLIENT_ID"]);
        Assert.Equal("my_secret_#1", parsed["TELEGRAM_SECRET_TOKEN"]);
        Assert.Equal(string.Empty, parsed["EMPTY_KEY"]);
        Assert.False(parsed.ContainsKey("MALFORMED_LINE"));
    }

    [Theory]
    [InlineData("POSTGRES_CONNECTION_STRING", "Host=postgres;Database=trading_agent;Username=trader;Password=trader", true)]
    [InlineData("POSTGRES_CONNECTION_STRING", "Host=localhost;Port=5432;Database=trading_agent;Username=trader;Password=trader", false)]
    [InlineData("REDIS_CONNECTION_STRING", "redis:6379", true)]
    [InlineData("REDIS_CONNECTION_STRING", "localhost:16379", false)]
    [InlineData("DHAN_CLIENT_ID", "123456", false)]
    public void IsDockerOnlyEndpoint_DetectsContainerHostnamesAccurately(string key, string value, bool expected)
    {
        Assert.Equal(expected, DotEnvLoader.IsDockerOnlyEndpoint(key, value));
    }

    [Fact]
    public void LoadFromRepositoryRoot_SkipsDockerHostsAndPreservesExistingEnvVars()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"dotenv-test-{Guid.NewGuid():N}");
        var nestedDir = Path.Combine(tempDir, "src", "TradingAgent.Host");
        Directory.CreateDirectory(nestedDir);

        var testKey = $"TEST_AGENT_KEY_{Guid.NewGuid():N}";
        var existingKey = $"TEST_EXISTING_{Guid.NewGuid():N}";

        try
        {
            Environment.SetEnvironmentVariable(existingKey, "already-set");
            File.WriteAllText(
                Path.Combine(tempDir, ".env"),
                $"{testKey}=from-dotenv\n{existingKey}=from-file\nPOSTGRES_CONNECTION_STRING=Host=postgres;Database=trading_agent\n");

            var found = DotEnvLoader.LoadFromRepositoryRoot(nestedDir, skipDockerOnlyHosts: true);

            Assert.Equal(Path.Combine(tempDir, ".env"), found);
            Assert.Equal("from-dotenv", Environment.GetEnvironmentVariable(testKey));
            Assert.Equal("already-set", Environment.GetEnvironmentVariable(existingKey));
        }
        finally
        {
            Environment.SetEnvironmentVariable(testKey, null);
            Environment.SetEnvironmentVariable(existingKey, null);
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void HasExplicitProcessOverride_DistinguishesProcessOverrideFromAmbientUserMachineValues()
    {
        var key = $"TEST_AMBIENT_{Guid.NewGuid():N}";
        try
        {
            Environment.SetEnvironmentVariable(key, "stale-user-token");
            Assert.False(DotEnvLoader.HasExplicitProcessOverride(key, userValue: "stale-user-token", machineValue: null));
            Assert.False(DotEnvLoader.HasExplicitProcessOverride(key, userValue: null, machineValue: "stale-user-token"));
            Assert.True(DotEnvLoader.HasExplicitProcessOverride(key, userValue: "other", machineValue: "other2"));
        }
        finally
        {
            Environment.SetEnvironmentVariable(key, null);
        }
    }
}
