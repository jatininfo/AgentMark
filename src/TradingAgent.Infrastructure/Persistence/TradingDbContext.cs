using Microsoft.EntityFrameworkCore;
using TradingAgent.Domain.Enums;

namespace TradingAgent.Infrastructure.Persistence;

public sealed class TradeProposalEntity
{
    public Guid ProposalId { get; set; }
    public Guid? PortfolioId { get; set; }
    public Guid SignalId { get; set; }
    public string Underlying { get; set; } = string.Empty;
    public TradeDirection Direction { get; set; }
    public string ContractJson { get; set; } = "{}";
    public int Quantity { get; set; }
    public int Lots { get; set; }
    public decimal EntryPrice { get; set; }
    public decimal HardSlPrice { get; set; }
    public decimal Target1Price { get; set; }
    public decimal StructuralSlFutures { get; set; }
    public decimal MaxRiskInr { get; set; }
    public int AiConfidenceScore { get; set; }
    public AiApprovalMode AiApprovalMode { get; set; }
    public decimal AiCalibratedScore { get; set; }
    public int AiMinimumScore { get; set; }
    public bool AiApprovedForExecution { get; set; }
    public bool AiUsedFallback { get; set; }
    public AiAlignment AiAlignment { get; set; }
    public bool AiDisagreement { get; set; }
    public int AiHistoricalSampleCount { get; set; }
    public string? AiGateReason { get; set; }
    public bool AiGateAllowed { get; set; }
    public string AiRationaleJson { get; set; } = "[]";
    public ProposalStatus Status { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public DateTime ExpiresAtUtc { get; set; }
    public DateTime? DecidedAtUtc { get; set; }
    public string? DecisionNotes { get; set; }
    public long? TelegramMessageId { get; set; }
}

public sealed class OrderAuditLogEntity
{
    public Guid AuditId { get; set; }
    public Guid ProposalId { get; set; }
    public Guid? PortfolioId { get; set; }
    public string CorrelationId { get; set; } = string.Empty;
    public string? BrokerOrderId { get; set; }
    public string SecurityId { get; set; } = string.Empty;
    public string TradingSymbol { get; set; } = string.Empty;
    public OrderSide Side { get; set; }
    public OrderType OrderType { get; set; }
    public int Quantity { get; set; }
    public decimal RequestedPrice { get; set; }
    public decimal TriggerPrice { get; set; }
    public decimal? FillPrice { get; set; }
    public BrokerOrderStatus Status { get; set; }
    public string ExecutionMode { get; set; } = "PAPER";
    public string? ErrorMessage { get; set; }
    public DateTime CreatedAtUtc { get; set; }
}

public sealed class StrategySignalLogEntity
{
    public Guid LogId { get; set; }
    public Guid SignalId { get; set; }
    public string StrategyName { get; set; } = string.Empty;
    public string Underlying { get; set; } = string.Empty;
    public TradeDirection Direction { get; set; }
    public decimal FuturesPrice { get; set; }
    public decimal Rvol { get; set; }
    public decimal Vix { get; set; }
    public decimal Vix5DaySlope { get; set; }
    public bool PassedFilters { get; set; }
    public string OutcomeReason { get; set; } = string.Empty;
    public DateTime RecordedAtUtc { get; set; }
    public string GateStage { get; set; } = "SIGNAL";
    public string ExecutionMode { get; set; } = "PAPER";
    public decimal SessionVwap { get; set; }
    public decimal Ema20 { get; set; }
    public int SqueezeBarsCount { get; set; }
    public decimal CandleClosePosition { get; set; }
    public decimal Atr5m { get; set; }
    public Guid? ProposalId { get; set; }
    public decimal ExecutePrice { get; set; }
    public decimal StopLossPrice { get; set; }
    public decimal TargetPrice { get; set; }
    public decimal RiskRewardRatio { get; set; }
}

public sealed class PositionEntity
{
    public Guid PositionId { get; set; }
    public Guid ProposalId { get; set; }
    public Guid? PortfolioId { get; set; }
    public string Underlying { get; set; } = string.Empty;
    public string FuturesSecurityId { get; set; } = string.Empty;
    public string OptionSecurityId { get; set; } = string.Empty;
    public string TradingSymbol { get; set; } = string.Empty;
    public TradeDirection Direction { get; set; }
    public decimal EntryPrice { get; set; }
    public int InitialQuantity { get; set; }
    public int RemainingQuantity { get; set; }
    public int LotSize { get; set; }
    public decimal StructuralSlFutures { get; set; }
    public decimal SessionVwapAtEntry { get; set; }
    public decimal HardSlPrice { get; set; }
    public decimal Target1Price { get; set; }
    public decimal HardSlPct { get; set; }
    public int TimeStopMinutes { get; set; }
    public decimal TimeStopTargetPct { get; set; }
    public DateTime OpenedAtUtc { get; set; }
    public string? BrokerHardSlOrderId { get; set; }
    public bool IsTarget1Hit { get; set; }
    public bool IsBreakevenMoved { get; set; }
    public bool IsClosed { get; set; }
    public decimal RealizedPnlInr { get; set; }
    public decimal? ExitPrice { get; set; }
    public ExitReason ExitReason { get; set; }
    public DateTime? ClosedAtUtc { get; set; }
    public string StrategyName { get; set; } = "VSqueezeOptionStrategy";
    public string ExecutionMode { get; set; } = "PAPER";
    public decimal MaxFavorableExcursionPct { get; set; }
    public decimal MaxAdverseExcursionPct { get; set; }
    public decimal MaxRiskInr { get; set; }
    public int BrokerExitFilledQuantity { get; set; }
}

public sealed class PortfolioEntity
{
    public Guid PortfolioId { get; set; }
    public string OwnerKey { get; set; } = "default";
    public string Name { get; set; } = string.Empty;
    public PortfolioType Type { get; set; }
    public PortfolioStatus Status { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public DateTime? ArchivedAtUtc { get; set; }
    public decimal MaxRiskInr { get; set; }
    public bool IsSelected { get; set; }
}

public sealed class PortfolioLedgerEntryEntity
{
    public Guid EntryId { get; set; }
    public Guid PortfolioId { get; set; }
    public PortfolioLedgerEntryType EntryType { get; set; }
    public decimal AmountInr { get; set; }
    public decimal BalanceAfterInr { get; set; }
    public string Reference { get; set; } = string.Empty;
    public string? Notes { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public string CreatedBy { get; set; } = "system";
}

public sealed class TradingDbContext : DbContext
{
    public DbSet<TradeProposalEntity> TradeProposals => Set<TradeProposalEntity>();
    public DbSet<OrderAuditLogEntity> OrderAuditLogs => Set<OrderAuditLogEntity>();
    public DbSet<StrategySignalLogEntity> StrategySignalLogs => Set<StrategySignalLogEntity>();
    public DbSet<PositionEntity> Positions => Set<PositionEntity>();
    public DbSet<PortfolioEntity> Portfolios => Set<PortfolioEntity>();
    public DbSet<PortfolioLedgerEntryEntity> PortfolioLedgerEntries => Set<PortfolioLedgerEntryEntity>();

    public TradingDbContext(DbContextOptions<TradingDbContext> options) : base(options) { }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<TradeProposalEntity>(e =>
        {
            e.ToTable("trade_proposals");
            e.HasKey(x => x.ProposalId);
            e.Property(x => x.ContractJson).HasColumnType("jsonb");
            e.Property(x => x.AiRationaleJson).HasColumnType("jsonb");
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(32);
            e.Property(x => x.Direction).HasConversion<string>().HasMaxLength(16);
            e.Property(x => x.AiApprovalMode).HasConversion<string>().HasMaxLength(24);
            e.Property(x => x.AiAlignment).HasConversion<string>().HasMaxLength(16);
            e.Property(x => x.MaxRiskInr).HasPrecision(18, 2);
            e.HasIndex(x => new { x.Status, x.ExpiresAtUtc });
            e.HasIndex(x => x.CreatedAtUtc);
            e.HasIndex(x => x.PortfolioId);
        });

        modelBuilder.Entity<OrderAuditLogEntity>(e =>
        {
            e.ToTable("order_audit_logs");
            e.HasKey(x => x.AuditId);
            e.Property(x => x.Side).HasConversion<string>().HasMaxLength(8);
            e.Property(x => x.OrderType).HasConversion<string>().HasMaxLength(24);
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(24);
            e.Property(x => x.RequestedPrice).HasPrecision(18, 4);
            e.Property(x => x.TriggerPrice).HasPrecision(18, 4);
            e.Property(x => x.FillPrice).HasPrecision(18, 4);
            e.HasIndex(x => x.ProposalId);
            e.HasIndex(x => x.CorrelationId);
            e.HasIndex(x => x.PortfolioId);
        });

        modelBuilder.Entity<StrategySignalLogEntity>(e =>
        {
            e.ToTable("strategy_signal_logs");
            e.HasKey(x => x.LogId);
            e.Property(x => x.Direction).HasConversion<string>().HasMaxLength(16);
            e.Property(x => x.GateStage).HasMaxLength(32);
            e.Property(x => x.ExecutionMode).HasMaxLength(16);
            e.HasIndex(x => x.SignalId);
            e.HasIndex(x => x.RecordedAtUtc);
            e.HasIndex(x => new { x.StrategyName, x.RecordedAtUtc });
            e.HasIndex(x => x.GateStage);
        });

        modelBuilder.Entity<PositionEntity>(e =>
        {
            e.ToTable("positions");
            e.HasKey(x => x.PositionId);
            e.Property(x => x.Direction).HasConversion<string>().HasMaxLength(16);
            e.Property(x => x.ExitReason).HasConversion<string>().HasMaxLength(32);
            e.Property(x => x.StrategyName).HasMaxLength(64);
            e.Property(x => x.ExecutionMode).HasMaxLength(16);
            e.Property(x => x.EntryPrice).HasPrecision(18, 4);
            e.Property(x => x.RealizedPnlInr).HasPrecision(18, 2);
            e.Property(x => x.ExitPrice).HasPrecision(18, 4);
            e.Property(x => x.MaxRiskInr).HasPrecision(18, 2);
            e.HasIndex(x => x.IsClosed);
            e.HasIndex(x => x.ProposalId);
            e.HasIndex(x => x.StrategyName);
            e.HasIndex(x => x.PortfolioId);
        });

        modelBuilder.Entity<PortfolioEntity>(e =>
        {
            e.ToTable("portfolios");
            e.HasKey(x => x.PortfolioId);
            e.Property(x => x.OwnerKey).HasMaxLength(200).IsRequired();
            e.Property(x => x.Name).HasMaxLength(100).IsRequired();
            e.Property(x => x.Type).HasConversion<string>().HasMaxLength(16);
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(16);
            e.Property(x => x.MaxRiskInr).HasPrecision(18, 2);
            e.HasIndex(x => new { x.OwnerKey, x.Name }).IsUnique();
            e.HasIndex(x => new { x.OwnerKey, x.Status });
        });

        modelBuilder.Entity<PortfolioLedgerEntryEntity>(e =>
        {
            e.ToTable("portfolio_ledger_entries");
            e.HasKey(x => x.EntryId);
            e.Property(x => x.EntryType).HasConversion<string>().HasMaxLength(24);
            e.Property(x => x.AmountInr).HasPrecision(18, 2);
            e.Property(x => x.BalanceAfterInr).HasPrecision(18, 2);
            e.Property(x => x.Reference).HasMaxLength(200).IsRequired();
            e.Property(x => x.CreatedBy).HasMaxLength(200).IsRequired();
            e.HasIndex(x => new { x.PortfolioId, x.CreatedAtUtc });
            e.HasIndex(x => new { x.PortfolioId, x.Reference, x.EntryType }).IsUnique();
        });
    }
}
