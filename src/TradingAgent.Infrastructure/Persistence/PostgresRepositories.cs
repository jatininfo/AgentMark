using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using TradingAgent.Domain.Enums;
using TradingAgent.Domain.Interfaces;
using TradingAgent.Domain.Models;

namespace TradingAgent.Infrastructure.Persistence;

public sealed class PostgresTradeProposalRepository : ITradeProposalRepository
{
    private readonly IDbContextFactory<TradingDbContext> _factory;

    public PostgresTradeProposalRepository(IDbContextFactory<TradingDbContext> factory) => _factory = factory;

    public async Task CreateAsync(TradeProposal proposal, CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        db.TradeProposals.Add(ToEntity(proposal));
        await db.SaveChangesAsync(ct);
    }

    public async Task<TradeProposal?> GetByIdAsync(Guid proposalId, CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        var entity = await db.TradeProposals.AsNoTracking().FirstOrDefaultAsync(x => x.ProposalId == proposalId, ct);
        return entity is null ? null : ToDomain(entity);
    }

    public async Task UpdateStatusAsync(Guid proposalId, ProposalStatus status, string? notes = null, DateTime? decidedAtUtc = null, long? telegramMessageId = null, CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        var entity = await db.TradeProposals.FirstOrDefaultAsync(x => x.ProposalId == proposalId, ct);
        if (entity is null) return;

        entity.Status = status;
        if (notes is not null) entity.DecisionNotes = notes;
        if (decidedAtUtc.HasValue) entity.DecidedAtUtc = decidedAtUtc.Value;
        if (telegramMessageId.HasValue) entity.TelegramMessageId = telegramMessageId.Value;

        await db.SaveChangesAsync(ct);
    }

    public async Task<IReadOnlyList<TradeProposal>> GetExpiredNotifiedAsync(DateTime utcNow, CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        var list = await db.TradeProposals.AsNoTracking()
            .Where(x => x.Status == ProposalStatus.Notified && x.ExpiresAtUtc < utcNow)
            .ToListAsync(ct);
        return list.Select(ToDomain).ToList();
    }

    public async Task<IReadOnlyList<TradeProposal>> GetRecentAsync(int limit = 20, CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        var list = await db.TradeProposals.AsNoTracking()
            .OrderByDescending(x => x.CreatedAtUtc)
            .Take(limit)
            .ToListAsync(ct);
        return list.Select(ToDomain).ToList();
    }

    private static TradeProposalEntity ToEntity(TradeProposal p) => new()
    {
        ProposalId = p.ProposalId,
            PortfolioId = p.PortfolioId,
        SignalId = p.SignalId,
        Underlying = p.Underlying,
        Direction = p.Direction,
        ContractJson = JsonSerializer.Serialize(p.Contract),
        Quantity = p.Quantity,
        Lots = p.Lots,
        EntryPrice = p.EntryPrice,
        HardSlPrice = p.HardSlPrice,
        Target1Price = p.Target1Price,
        StructuralSlFutures = p.StructuralSlFutures,
        MaxRiskInr = p.MaxRiskInr,
        AiConfidenceScore = p.AiConfidenceScore,
         AiApprovalMode = p.AiApprovalMode,
         AiCalibratedScore = p.AiCalibratedScore,
         AiMinimumScore = p.AiMinimumScore,
         AiApprovedForExecution = p.AiApprovedForExecution,
         AiUsedFallback = p.AiUsedFallback,
         AiAlignment = p.AiAlignment,
         AiDisagreement = p.AiDisagreement,
         AiHistoricalSampleCount = p.AiHistoricalSampleCount,
         AiGateReason = p.AiGateReason,
         AiGateAllowed = p.AiGateAllowed,
        AiRationaleJson = JsonSerializer.Serialize(p.AiRationale),
        Status = p.Status,
        CreatedAtUtc = p.CreatedAtUtc,
        ExpiresAtUtc = p.ExpiresAtUtc,
        DecidedAtUtc = p.DecidedAtUtc,
        DecisionNotes = p.DecisionNotes,
        TelegramMessageId = p.TelegramMessageId
    };

    private static TradeProposal ToDomain(TradeProposalEntity e)
    {
        var contract = JsonSerializer.Deserialize<SelectedContract>(e.ContractJson)!;
        var rationale = JsonSerializer.Deserialize<List<string>>(e.AiRationaleJson) ?? [];
        return new TradeProposal(
            e.ProposalId, e.SignalId, e.Underlying, e.Direction, contract,
            e.Quantity, e.Lots, e.EntryPrice, e.HardSlPrice, e.Target1Price,
             e.StructuralSlFutures, e.MaxRiskInr, e.AiConfidenceScore, rationale,
             e.Status, e.CreatedAtUtc, e.ExpiresAtUtc, e.DecidedAtUtc, e.DecisionNotes, e.TelegramMessageId, e.PortfolioId,
             e.AiApprovalMode, e.AiCalibratedScore, e.AiMinimumScore, e.AiApprovedForExecution,
             e.AiUsedFallback, e.AiAlignment, e.AiDisagreement, e.AiHistoricalSampleCount, e.AiGateReason, e.AiGateAllowed);
    }
}

public sealed class PostgresOrderAuditRepository : IOrderAuditRepository
{
    private readonly IDbContextFactory<TradingDbContext> _factory;

    public PostgresOrderAuditRepository(IDbContextFactory<TradingDbContext> factory) => _factory = factory;

    public async Task AddAsync(OrderAuditRecord r, CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        db.OrderAuditLogs.Add(new OrderAuditLogEntity
        {
            AuditId = r.AuditId,
            ProposalId = r.ProposalId,
            PortfolioId = r.PortfolioId,
            CorrelationId = r.CorrelationId,
            BrokerOrderId = r.BrokerOrderId,
            SecurityId = r.SecurityId,
            TradingSymbol = r.TradingSymbol,
            Side = r.Side,
            OrderType = r.OrderType,
            Quantity = r.Quantity,
            RequestedPrice = r.RequestedPrice,
            TriggerPrice = r.TriggerPrice,
            FillPrice = r.FillPrice,
            Status = r.Status,
            ExecutionMode = r.ExecutionMode,
            ErrorMessage = r.ErrorMessage,
            CreatedAtUtc = r.CreatedAtUtc
        });
        await db.SaveChangesAsync(ct);
    }

    public async Task<IReadOnlyList<OrderAuditRecord>> GetByProposalIdAsync(Guid proposalId, CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        var items = await db.OrderAuditLogs.AsNoTracking()
            .Where(x => x.ProposalId == proposalId)
            .OrderBy(x => x.CreatedAtUtc)
            .ToListAsync(ct);
        return items.Select(e => new OrderAuditRecord(
            e.AuditId, e.ProposalId, e.CorrelationId, e.BrokerOrderId, e.SecurityId,
            e.TradingSymbol, e.Side, e.OrderType, e.Quantity, e.RequestedPrice,
            e.TriggerPrice, e.FillPrice, e.Status, e.ExecutionMode, e.ErrorMessage, e.CreatedAtUtc, e.PortfolioId)).ToList();
    }

    public async Task<IReadOnlyList<OrderAuditRecord>> GetRecentAsync(int limit = 15, CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        var items = await db.OrderAuditLogs.AsNoTracking()
            .OrderByDescending(x => x.CreatedAtUtc)
            .Take(limit)
            .ToListAsync(ct);
        return items.Select(e => new OrderAuditRecord(
            e.AuditId, e.ProposalId, e.CorrelationId, e.BrokerOrderId, e.SecurityId,
            e.TradingSymbol, e.Side, e.OrderType, e.Quantity, e.RequestedPrice,
            e.TriggerPrice, e.FillPrice, e.Status, e.ExecutionMode, e.ErrorMessage, e.CreatedAtUtc, e.PortfolioId)).ToList();
    }
}

public sealed class PostgresStrategySignalLogRepository : IStrategySignalLogRepository
{
    private readonly IDbContextFactory<TradingDbContext> _factory;

    public PostgresStrategySignalLogRepository(IDbContextFactory<TradingDbContext> factory) => _factory = factory;

    public async Task AddAsync(StrategySignalLogRecord r, CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        db.StrategySignalLogs.Add(new StrategySignalLogEntity
        {
            LogId = r.LogId,
            SignalId = r.SignalId,
            StrategyName = r.StrategyName,
            Underlying = r.Underlying,
            Direction = r.Direction,
            FuturesPrice = r.FuturesPrice,
            Rvol = r.Rvol,
            Vix = r.Vix,
            Vix5DaySlope = r.Vix5DaySlope,
            PassedFilters = r.PassedFilters,
            OutcomeReason = r.OutcomeReason,
            RecordedAtUtc = r.RecordedAtUtc,
            GateStage = r.GateStage,
            ExecutionMode = r.ExecutionMode,
            SessionVwap = r.SessionVwap,
            Ema20 = r.Ema20,
            SqueezeBarsCount = r.SqueezeBarsCount,
            CandleClosePosition = r.CandleClosePosition,
            Atr5m = r.Atr5m,
            ProposalId = r.ProposalId,
            ExecutePrice = r.ExecutePrice,
            StopLossPrice = r.StopLossPrice,
            TargetPrice = r.TargetPrice,
            RiskRewardRatio = r.RiskRewardRatio
        });
        await db.SaveChangesAsync(ct);
    }

    public async Task<IReadOnlyList<StrategySignalLogRecord>> GetRecentAsync(int limit = 100, CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        var items = await db.StrategySignalLogs.AsNoTracking()
            .OrderByDescending(x => x.RecordedAtUtc)
            .Take(Math.Clamp(limit, 1, 5000))
            .ToListAsync(ct);
        return items.Select(e => new StrategySignalLogRecord(
            e.LogId, e.SignalId, e.StrategyName, e.Underlying, e.Direction,
            e.FuturesPrice, e.Rvol, e.Vix, e.Vix5DaySlope, e.PassedFilters,
            e.OutcomeReason, e.RecordedAtUtc, e.GateStage, e.ExecutionMode,
            e.SessionVwap, e.Ema20, e.SqueezeBarsCount, e.CandleClosePosition,
            e.Atr5m, e.ProposalId, e.ExecutePrice, e.StopLossPrice, e.TargetPrice, e.RiskRewardRatio)).ToList();
    }
}

public sealed class PostgresPositionRepository : IPositionRepository
{
    private readonly IDbContextFactory<TradingDbContext> _factory;

    public PostgresPositionRepository(IDbContextFactory<TradingDbContext> factory) => _factory = factory;

    public async Task UpsertAsync(PositionState p, CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        var existing = await db.Positions.FirstOrDefaultAsync(x => x.PositionId == p.PositionId, ct);
        if (existing is null)
        {
            existing = new PositionEntity { PositionId = p.PositionId };
            db.Positions.Add(existing);
        }

        existing.ProposalId = p.ProposalId;
        existing.PortfolioId = p.PortfolioId;
        existing.Underlying = p.Underlying;
        existing.FuturesSecurityId = p.FuturesSecurityId;
        existing.OptionSecurityId = p.OptionSecurityId;
        existing.TradingSymbol = p.TradingSymbol;
        existing.Direction = p.Direction;
        existing.EntryPrice = p.EntryPrice;
        existing.InitialQuantity = p.InitialQuantity;
        existing.RemainingQuantity = p.RemainingQuantity;
        existing.LotSize = p.LotSize;
        existing.StructuralSlFutures = p.StructuralSlFutures;
        existing.SessionVwapAtEntry = p.SessionVwapAtEntry;
        existing.HardSlPrice = p.HardSlPrice;
        existing.Target1Price = p.Target1Price;
        existing.HardSlPct = p.HardSlPct;
        existing.TimeStopMinutes = p.TimeStopMinutes;
        existing.TimeStopTargetPct = p.TimeStopTargetPct;
        existing.OpenedAtUtc = p.OpenedAtUtc;
        existing.BrokerHardSlOrderId = p.BrokerHardSlOrderId;
        existing.IsTarget1Hit = p.IsTarget1Hit;
        existing.IsBreakevenMoved = p.IsBreakevenMoved;
        existing.IsClosed = p.IsClosed;
        existing.RealizedPnlInr = p.RealizedPnlInr;
        existing.ExitPrice = p.ExitPrice;
        existing.ExitReason = p.ExitReason;
        existing.ClosedAtUtc = p.ClosedAtUtc;
        existing.StrategyName = p.StrategyName;
        existing.ExecutionMode = p.ExecutionMode;
        existing.MaxFavorableExcursionPct = p.MaxFavorableExcursionPct;
        existing.MaxAdverseExcursionPct = p.MaxAdverseExcursionPct;
        existing.MaxRiskInr = p.MaxRiskInr;
        existing.BrokerExitFilledQuantity = p.BrokerExitFilledQuantity;

        await db.SaveChangesAsync(ct);
    }

    public async Task<IReadOnlyList<PositionState>> GetOpenPositionsAsync(CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        var items = await db.Positions.AsNoTracking().Where(x => !x.IsClosed).ToListAsync(ct);
        return items.Select(ToDomain).ToList();
    }

    public async Task<IReadOnlyList<PositionState>> GetRecentAsync(int limit = 100, CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        var items = await db.Positions.AsNoTracking()
            .OrderByDescending(x => x.OpenedAtUtc)
            .Take(Math.Clamp(limit, 1, 5000))
            .ToListAsync(ct);
        return items.Select(ToDomain).ToList();
    }

    public async Task<PositionState?> GetByIdAsync(Guid positionId, CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        var e = await db.Positions.AsNoTracking().FirstOrDefaultAsync(x => x.PositionId == positionId, ct);
        return e is null ? null : ToDomain(e);
    }

    private static PositionState ToDomain(PositionEntity e) => new(
        e.PositionId, e.ProposalId, e.Underlying, e.FuturesSecurityId, e.OptionSecurityId,
        e.TradingSymbol, e.Direction, e.EntryPrice, e.InitialQuantity, e.RemainingQuantity,
        e.LotSize, e.StructuralSlFutures, e.SessionVwapAtEntry, e.HardSlPrice, e.Target1Price,
        e.HardSlPct, e.TimeStopMinutes, e.TimeStopTargetPct, e.OpenedAtUtc, e.BrokerHardSlOrderId,
        e.IsTarget1Hit, e.IsBreakevenMoved, e.IsClosed, e.RealizedPnlInr, e.ExitPrice,
        e.ExitReason, e.ClosedAtUtc, e.StrategyName, e.ExecutionMode,
        e.MaxFavorableExcursionPct, e.MaxAdverseExcursionPct, e.MaxRiskInr, e.PortfolioId,
        e.BrokerExitFilledQuantity);
}
