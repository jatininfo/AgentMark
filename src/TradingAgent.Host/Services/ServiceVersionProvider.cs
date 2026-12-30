using System.Reflection;
using System.Runtime.InteropServices;

namespace TradingAgent.Host.Services;

public sealed record ServiceVersionInfo(
    string Name,
    string Role,
    string Version,
    string BuildNumber,
    string AssemblyVersion);

public sealed record SystemVersionSnapshot(
    string Application,
    string Version,
    string BuildNumber,
    string Runtime,
    string Environment,
    DateTime CheckedAtUtc,
    IReadOnlyList<ServiceVersionInfo> Services);

public static class ServiceVersionProvider
{
    private static readonly (string AssemblyName, string Role)[] ServiceCatalog =
    [
        ("TradingAgent.Host", "API, SignalR & Worker Host"),
        ("TradingAgent.Agent", "AI & HITL Orchestrator"),
        ("TradingAgent.Strategies", "V-Squeeze & Strategy Engine"),
        ("TradingAgent.Scanners", "Universal Market Scanners"),
        ("TradingAgent.Execution", "Paper/Live Execution & Risk Gate"),
        ("TradingAgent.MarketData", "Market Data, Option Chain & NSE MCP"),
        ("TradingAgent.DhanClient", "DhanHQ REST & WebSocket Client"),
        ("TradingAgent.Analytics", "Technical Indicators & SMC"),
        ("TradingAgent.Intelligence", "LLM Rationale & Market Sentiment"),
        ("TradingAgent.Infrastructure", "PostgreSQL, Redis & Portfolio Ledger"),
        ("TradingAgent.Domain", "Core Domain Models & Contracts")
    ];

    public static SystemVersionSnapshot GetSnapshot(string environmentName, DateTime utcNow)
    {
        var services = new List<ServiceVersionInfo>(ServiceCatalog.Length);
        foreach (var (assemblyName, role) in ServiceCatalog)
        {
            services.Add(ReadAssemblyVersion(assemblyName, role));
        }

        var host = services[0];
        return new SystemVersionSnapshot(
            Application: "AgentMark",
            Version: host.Version,
            BuildNumber: host.BuildNumber,
            Runtime: RuntimeInformation.FrameworkDescription,
            Environment: environmentName,
            CheckedAtUtc: utcNow,
            Services: services);
    }

    public static ServiceVersionInfo ReadAssemblyVersion(string assemblyName, string role)
    {
        Assembly? asm = AppDomain.CurrentDomain.GetAssemblies()
            .FirstOrDefault(a => string.Equals(a.GetName().Name, assemblyName, StringComparison.OrdinalIgnoreCase));

        if (asm is null)
        {
            try
            {
                asm = Assembly.Load(new AssemblyName(assemblyName));
            }
            catch
            {
                return new ServiceVersionInfo(assemblyName, role, "unknown", "0", "0.0.0.0");
            }
        }

        var rawInfo = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        var cleanInfo = rawInfo?.Split('+', 2)[0];
        var asmVer = asm.GetName().Version;
        var fileVer = asm.GetCustomAttribute<AssemblyFileVersionAttribute>()?.Version;

        var version = !string.IsNullOrWhiteSpace(cleanInfo)
            ? cleanInfo!
            : asmVer is not null
                ? $"{asmVer.Major}.{asmVer.Minor}.{asmVer.Build}"
                : !string.IsNullOrWhiteSpace(fileVer)
                    ? fileVer!
                    : "1.0.0";

        var buildNumber = ExtractBuildNumber(version, asmVer);
        return new ServiceVersionInfo(
            Name: assemblyName,
            Role: role,
            Version: version,
            BuildNumber: buildNumber,
            AssemblyVersion: asmVer?.ToString() ?? fileVer ?? version);
    }

    private static string ExtractBuildNumber(string version, Version? asmVer)
    {
        var parts = version.Split('.', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length >= 3 && int.TryParse(parts[2], out _))
        {
            return parts[2];
        }
        return asmVer is not null && asmVer.Build >= 0 ? asmVer.Build.ToString() : "0";
    }
}
