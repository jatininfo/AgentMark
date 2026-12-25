using System.Threading.RateLimiting;
using Microsoft.Extensions.Options;
using TradingAgent.Domain.Configuration;

namespace TradingAgent.DhanClient;

public sealed class DhanRateLimiters : IDisposable
{
    public RateLimiter OrderLimiter { get; }
    public RateLimiter DataLimiter { get; }
    public RateLimiter OptionChainLimiter { get; }

    public DhanRateLimiters(IOptions<DhanOptions> options)
    {
        var opt = options.Value;

        OrderLimiter = new TokenBucketRateLimiter(new TokenBucketRateLimiterOptions
        {
            TokenLimit = Math.Max(1, opt.OrderRateLimitPerSecond),
            TokensPerPeriod = Math.Max(1, opt.OrderRateLimitPerSecond),
            ReplenishmentPeriod = TimeSpan.FromSeconds(1),
            QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
            QueueLimit = 50,
            AutoReplenishment = true
        });

        DataLimiter = new TokenBucketRateLimiter(new TokenBucketRateLimiterOptions
        {
            TokenLimit = Math.Max(1, opt.DataRateLimitPerSecond),
            TokensPerPeriod = Math.Max(1, opt.DataRateLimitPerSecond),
            ReplenishmentPeriod = TimeSpan.FromSeconds(1),
            QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
            QueueLimit = 50,
            AutoReplenishment = true
        });

        // DhanHQ Option Chain allows 1 unique request every 3 seconds.
        OptionChainLimiter = new TokenBucketRateLimiter(new TokenBucketRateLimiterOptions
        {
            TokenLimit = 1,
            TokensPerPeriod = 1,
            ReplenishmentPeriod = TimeSpan.FromMilliseconds(Math.Max(1000, opt.OptionChainMinIntervalMs)),
            QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
            QueueLimit = 20,
            AutoReplenishment = true
        });
    }

    public void Dispose()
    {
        OrderLimiter.Dispose();
        DataLimiter.Dispose();
        OptionChainLimiter.Dispose();
    }
}
