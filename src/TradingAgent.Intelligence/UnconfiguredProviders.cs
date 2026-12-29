using TradingAgent.Domain.Universal;

namespace TradingAgent.Intelligence;

/// <summary>
/// Honest placeholder adapter for corporate fundamentals until a licensed vendor API is configured.
/// Never invents/estimates missing fundamentals — returns null so scanners mark candidates Provisional.
/// </summary>
public sealed class UnconfiguredFundamentalsProvider : IFundamentalsProvider
{
    public string ProviderId => "FUNDAMENTALS_API";
    public string ProviderName => "Corporate Fundamentals Provider (Not Configured)";
    public bool IsConfigured => false;

    public Task<FundamentalSnapshot?> GetFundamentalsAsync(string symbol, CancellationToken ct = default) =>
        Task.FromResult<FundamentalSnapshot?>(null);
}

/// <summary>
/// Honest placeholder adapter for FII/DII institutional flows until an authorized provider is configured.
/// </summary>
public sealed class UnconfiguredFiiDiiProvider : IFiiDiiProvider
{
    public string ProviderId => "FII_DII_API";
    public string ProviderName => "FII / DII Flows Provider (Not Configured)";
    public bool IsConfigured => false;

    public Task<FiiDiiSnapshot?> GetLatestFlowsAsync(CancellationToken ct = default) =>
        Task.FromResult<FiiDiiSnapshot?>(null);
}
