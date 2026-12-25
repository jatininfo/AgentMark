using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TradingAgent.Domain.Configuration;
using TradingAgent.Domain.Enums;
using TradingAgent.Domain.Interfaces;
using TradingAgent.Domain.Time;

namespace TradingAgent.Infrastructure.BackgroundJobs;

/// <summary>
/// Sweeps NOTIFIED proposals whose TTL has elapsed and marks them EXPIRED.
/// </summary>
public sealed class ProposalExpirySweeper : BackgroundService
{
    private readonly ITradeProposalRepository _proposalRepo;
    private readonly ITelegramHitlService _telegram;
    private readonly InfrastructureOptions _options;
    private readonly IClock _clock;
    private readonly ILogger<ProposalExpirySweeper> _logger;

    public ProposalExpirySweeper(
        ITradeProposalRepository proposalRepo,
        ITelegramHitlService telegram,
        IOptions<InfrastructureOptions> options,
        IClock clock,
        ILogger<ProposalExpirySweeper> logger)
    {
        _proposalRepo = proposalRepo;
        _telegram = telegram;
        _options = options.Value;
        _clock = clock;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var interval = TimeSpan.FromSeconds(Math.Max(5, _options.ProposalSweeperIntervalSeconds));
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var expired = await _proposalRepo.GetExpiredNotifiedAsync(_clock.UtcNow, stoppingToken);
                foreach (var p in expired)
                {
                    await _proposalRepo.UpdateStatusAsync(p.ProposalId, ProposalStatus.Expired, "TTL elapsed", _clock.UtcNow, ct: stoppingToken);
                    if (p.TelegramMessageId.HasValue)
                    {
                        await _telegram.UpdateProposalMessageAsync(p.TelegramMessageId.Value, $"⌛ EXPIRED: {p.Contract.TradingSymbol} (TTL elapsed)", stoppingToken);
                    }
                    _logger.LogInformation("Proposal {ProposalId} expired automatically", p.ProposalId);
                }
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                _logger.LogWarning(ex, "Error in ProposalExpirySweeper iteration");
            }

            await Task.Delay(interval, stoppingToken);
        }
    }
}
