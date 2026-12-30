using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using System.Collections.Concurrent;
using System.Data;
using TradingAgent.Domain.Configuration;
using TradingAgent.Domain.Enums;
using TradingAgent.Domain.Interfaces;
using TradingAgent.Domain.Models;
using TradingAgent.Domain.Time;
using TradingAgent.Infrastructure.Persistence;

namespace TradingAgent.Infrastructure;

public sealed class PortfolioService : IPortfolioService
{
    private readonly IDbContextFactory<TradingDbContext> _factory;
    private readonly IPositionRepository _positions;
    private readonly IRedisStateService _redis;
    private readonly IClock _clock;
    private readonly RiskOptions? _riskOptions;
    private readonly ConcurrentDictionary<string, Guid> _selected = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<Guid, SemaphoreSlim> _cashLocks = new();
    private readonly SemaphoreSlim _schemaLock = new(1, 1);
    private volatile bool _schemaReady;

    public PortfolioService(
        IDbContextFactory<TradingDbContext> factory,
        IPositionRepository positions,
        IRedisStateService redis,
        IClock clock,
        IOptions<RiskOptions>? riskOptions = null)
    {
        _factory = factory;
        _positions = positions;
        _redis = redis;
        _clock = clock;
        _riskOptions = riskOptions?.Value;
    }

    private async Task EnsureSchemaInitializedAsync(CancellationToken ct)
    {
        if (_schemaReady) return;
        await _schemaLock.WaitAsync(ct);
        try
        {
            if (_schemaReady) return;
            await using var db = await _factory.CreateDbContextAsync(ct);
            if (db.Database.IsRelational())
            {
                await PortfolioSchemaBootstrapper.EnsureSchemaAsync(_factory, ct);
            }
            _schemaReady = true;
        }
        finally
        {
            _schemaLock.Release();
        }
    }

    public async Task<IReadOnlyList<Portfolio>> GetPortfoliosAsync(string ownerKey, CancellationToken ct = default)
    {
        await EnsureSchemaInitializedAsync(ct);
        var normalizedOwner = PortfolioValidation.NormalizeOwnerKey(ownerKey);
        await using var db = await _factory.CreateDbContextAsync(ct);
        var entities = await db.Portfolios.AsNoTracking()
            .Where(x => x.OwnerKey == normalizedOwner)
            .OrderBy(x => x.Status)
            .ThenBy(x => x.Name)
            .ToListAsync(ct);
        return entities.Select(ToDomain).ToList();
    }

    public async Task<Portfolio?> GetByIdAsync(Guid portfolioId, string ownerKey, CancellationToken ct = default)
    {
        await EnsureSchemaInitializedAsync(ct);
        var normalizedOwner = PortfolioValidation.NormalizeOwnerKey(ownerKey);
        await using var db = await _factory.CreateDbContextAsync(ct);
        var entity = await db.Portfolios.AsNoTracking()
            .FirstOrDefaultAsync(x => x.PortfolioId == portfolioId && x.OwnerKey == normalizedOwner, ct);
        return entity is null ? null : ToDomain(entity);
    }

    public async Task<Portfolio> CreateAsync(string ownerKey, CreatePortfolioRequest request, CancellationToken ct = default)
    {
        await EnsureSchemaInitializedAsync(ct);
        var nameError = PortfolioValidation.ValidateName(request.Name);
        if (nameError.Length > 0) throw new ArgumentException(nameError, nameof(request));
        if (!Enum.IsDefined(request.Type)) throw new ArgumentException("Unsupported portfolio type.", nameof(request));

        var entity = new PortfolioEntity
        {
            PortfolioId = Guid.NewGuid(),
            OwnerKey = PortfolioValidation.NormalizeOwnerKey(ownerKey),
            Name = request.Name.Trim(),
            Type = request.Type,
            Status = PortfolioStatus.Active,
            CreatedAtUtc = _clock.UtcNow
        };

        await using var db = await _factory.CreateDbContextAsync(ct);
        var normalizedName = request.Name.Trim();
        if (await db.Portfolios.AsNoTracking().AnyAsync(
                x => x.OwnerKey == entity.OwnerKey && x.Name == normalizedName, ct))
        {
            throw new InvalidOperationException("A portfolio with this name already exists.");
        }

        db.Portfolios.Add(entity);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException?.Message.Contains("unique", StringComparison.OrdinalIgnoreCase) == true)
        {
            throw new InvalidOperationException("A portfolio with this name already exists.", ex);
        }
        return ToDomain(entity);
    }

    public async Task<Portfolio> SelectAsync(Guid portfolioId, string ownerKey, CancellationToken ct = default)
    {
        await EnsureSchemaInitializedAsync(ct);
        var normalizedOwner = PortfolioValidation.NormalizeOwnerKey(ownerKey);
        await using var db = await _factory.CreateDbContextAsync(ct);
        var target = await db.Portfolios.FirstOrDefaultAsync(
            x => x.PortfolioId == portfolioId && x.OwnerKey == normalizedOwner, ct)
            ?? throw new KeyNotFoundException("Portfolio was not found.");
        if (target.Status != PortfolioStatus.Active) throw new InvalidOperationException("Archived portfolios cannot be selected.");

        var peers = await db.Portfolios
            .Where(x => x.OwnerKey == normalizedOwner && x.Type == target.Type && x.IsSelected)
            .ToListAsync(ct);
        foreach (var peer in peers) peer.IsSelected = false;
        target.IsSelected = true;
        await db.SaveChangesAsync(ct);

        _selected[SelectionKey(ownerKey, target.Type)] = target.PortfolioId;
        return ToDomain(target);
    }

    public async Task<Portfolio> GetExecutionPortfolioAsync(string ownerKey, ExecutionMode executionMode, CancellationToken ct = default)
    {
        await EnsureSchemaInitializedAsync(ct);
        var type = executionMode == ExecutionMode.Live ? PortfolioType.Real : PortfolioType.Virtual;
        var key = SelectionKey(ownerKey, type);
        if (_selected.TryGetValue(key, out var selectedId))
        {
            var selected = await GetByIdAsync(selectedId, ownerKey, ct);
            if (selected is { Status: PortfolioStatus.Active }) return selected;
            _selected.TryRemove(key, out _);
        }

        var normalizedOwner = PortfolioValidation.NormalizeOwnerKey(ownerKey);
        await using (var db = await _factory.CreateDbContextAsync(ct))
        {
            var persistedSelected = await db.Portfolios.AsNoTracking()
                .FirstOrDefaultAsync(x => x.OwnerKey == normalizedOwner && x.Type == type && x.Status == PortfolioStatus.Active && x.IsSelected, ct);
            if (persistedSelected is not null)
            {
                _selected[key] = persistedSelected.PortfolioId;
                return ToDomain(persistedSelected);
            }
        }

        var existing = (await GetPortfoliosAsync(ownerKey, ct))
            .FirstOrDefault(x => x.Type == type && x.Status == PortfolioStatus.Active);
        if (existing is not null)
        {
            await EnsureDefaultSeedIfEmptyAsync(existing, ownerKey, ct);
            _selected[key] = existing.PortfolioId;
            return existing;
        }

        var created = await CreateAsync(ownerKey, new CreatePortfolioRequest(type == PortfolioType.Real ? "Real" : "Virtual", type), ct);
        await EnsureDefaultSeedIfEmptyAsync(created, ownerKey, ct);
        _selected[key] = created.PortfolioId;
        return created;
    }

    private async Task EnsureDefaultSeedIfEmptyAsync(Portfolio portfolio, string ownerKey, CancellationToken ct)
    {
        var seedCapital = _riskOptions?.CapitalInr ?? 200_000m;
        if (seedCapital <= 0m) return;

        await using var db = await _factory.CreateDbContextAsync(ct);
        var hasLedger = await db.PortfolioLedgerEntries.AsNoTracking()
            .AnyAsync(x => x.PortfolioId == portfolio.PortfolioId, ct);
        if (hasLedger) return;

        await DepositAsync(
            portfolio.PortfolioId,
            ownerKey,
            new PortfolioCashMovementRequest(decimal.Round(seedCapital, 2), $"Initial {portfolio.Type} capital"),
            ct);
    }

    public Task<PortfolioLedgerEntry> DepositAsync(
        Guid portfolioId,
        string ownerKey,
        PortfolioCashMovementRequest request,
        CancellationToken ct = default) =>
        ApplyCashMovementAsync(portfolioId, ownerKey, request, PortfolioLedgerEntryType.Deposit, ct);

    public Task<PortfolioLedgerEntry> WithdrawAsync(
        Guid portfolioId,
        string ownerKey,
        PortfolioCashMovementRequest request,
        CancellationToken ct = default) =>
        ApplyCashMovementAsync(portfolioId, ownerKey, request, PortfolioLedgerEntryType.Withdrawal, ct);

    public async Task<PortfolioSummary> GetSummaryAsync(Guid portfolioId, string ownerKey, CancellationToken ct = default)
    {
        await EnsureSchemaInitializedAsync(ct);
        var portfolio = await GetOwnedEntityAsync(portfolioId, ownerKey, ct)
            ?? throw new KeyNotFoundException("Portfolio was not found.");

        await using var db = await _factory.CreateDbContextAsync(ct);
        var ledger = await db.PortfolioLedgerEntries.AsNoTracking()
            .Where(x => x.PortfolioId == portfolioId)
            .ToListAsync(ct);
        var positions = await db.Positions.AsNoTracking()
            .Where(x => x.PortfolioId == portfolioId)
            .ToListAsync(ct);

        var deposited = ledger.Where(x => x.EntryType == PortfolioLedgerEntryType.Deposit).Sum(x => x.AmountInr);
        var withdrawn = ledger.Where(x => x.EntryType == PortfolioLedgerEntryType.Withdrawal).Sum(x => Math.Abs(x.AmountInr));
        var cash = ledger.Sum(x => x.AmountInr);
        var open = positions.Where(x => !x.IsClosed).ToList();
        var exposure = open.Sum(x => x.EntryPrice * x.RemainingQuantity);
        var realized = positions.Where(x => x.IsClosed).Sum(x => x.RealizedPnlInr);
        var unrealized = 0m;
        foreach (var position in open)
        {
            var ltp = await _redis.GetLtpAsync(position.OptionSecurityId, ct);
            if (ltp.HasValue)
            {
                var isShortSpot = position.Target1Price > 0m && position.HardSlPrice > 0m && position.Target1Price < position.HardSlPrice;
                unrealized += (isShortSpot ? position.EntryPrice - ltp.Value : ltp.Value - position.EntryPrice) * position.RemainingQuantity;
            }
        }

        var equity = cash + realized + unrealized;
        var available = Math.Max(0m, cash - exposure + realized + unrealized);
        return new PortfolioSummary(
            portfolio.PortfolioId,
            portfolio.Name,
            portfolio.Type,
            portfolio.Status,
            deposited,
            withdrawn,
            cash,
            exposure,
            realized,
            unrealized,
            equity,
            available,
            portfolio.MaxRiskInr,
            _clock.UtcNow);
    }

    public async Task<IReadOnlyList<PortfolioLedgerEntry>> GetLedgerAsync(Guid portfolioId, string ownerKey, int limit = 100, CancellationToken ct = default)
    {
        await EnsureSchemaInitializedAsync(ct);
        _ = await GetOwnedEntityAsync(portfolioId, ownerKey, ct)
            ?? throw new KeyNotFoundException("Portfolio was not found.");
        await using var db = await _factory.CreateDbContextAsync(ct);
        var entries = await db.PortfolioLedgerEntries.AsNoTracking()
            .Where(x => x.PortfolioId == portfolioId)
            .OrderByDescending(x => x.CreatedAtUtc)
            .Take(Math.Clamp(limit, 1, 1000))
            .ToListAsync(ct);
        return entries.Select(ToDomain).ToList();
    }

    public async Task<Portfolio> SetRiskLimitAsync(Guid portfolioId, string ownerKey, PortfolioRiskLimitRequest request, CancellationToken ct = default)
    {
        if (request.MaxRiskInr < 0m) throw new ArgumentException("Portfolio risk limit cannot be negative.", nameof(request));
        await EnsureSchemaInitializedAsync(ct);
        await using var db = await _factory.CreateDbContextAsync(ct);
        var entity = await db.Portfolios.FirstOrDefaultAsync(
            x => x.PortfolioId == portfolioId && x.OwnerKey == PortfolioValidation.NormalizeOwnerKey(ownerKey), ct)
            ?? throw new KeyNotFoundException("Portfolio was not found.");
        entity.MaxRiskInr = request.MaxRiskInr;
        await db.SaveChangesAsync(ct);
        return ToDomain(entity);
    }

    public async Task<bool> CanOpenPositionAsync(Guid portfolioId, string ownerKey, decimal requiredRiskInr, CancellationToken ct = default)
    {
        if (requiredRiskInr < 0m) return false;
        await EnsureSchemaInitializedAsync(ct);
        var portfolio = await GetOwnedEntityAsync(portfolioId, ownerKey, ct);
        if (portfolio is null || portfolio.Status != PortfolioStatus.Active) return false;

        var summary = await GetSummaryAsync(portfolioId, portfolio.OwnerKey, ct);
        if (summary.AvailableBuyingPowerInr < requiredRiskInr) return false;
        if (summary.PortfolioRiskCapInr > 0m)
        {
            await using var db = await _factory.CreateDbContextAsync(ct);
            var openRisk = await db.Positions.AsNoTracking()
                .Where(x => x.PortfolioId == portfolioId && !x.IsClosed)
                .SumAsync(x => x.MaxRiskInr, ct);
            if (openRisk + requiredRiskInr > summary.PortfolioRiskCapInr) return false;
        }

        return true;
    }

    private async Task<PortfolioLedgerEntry> ApplyCashMovementAsync(
        Guid portfolioId,
        string ownerKey,
        PortfolioCashMovementRequest request,
        PortfolioLedgerEntryType entryType,
        CancellationToken ct)
    {
        var amountError = PortfolioValidation.ValidateFundingAmount(request.AmountInr);
        if (amountError.Length > 0) throw new ArgumentException(amountError, nameof(request));
        await EnsureSchemaInitializedAsync(ct);

        var gate = _cashLocks.GetOrAdd(portfolioId, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct);
        try
        {
            await using var db = await _factory.CreateDbContextAsync(ct);
            await using var transaction = db.Database.IsRelational()
                ? await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct)
                : await db.Database.BeginTransactionAsync(ct);

            var portfolio = await db.Portfolios.FirstOrDefaultAsync(
                x => x.PortfolioId == portfolioId && x.OwnerKey == PortfolioValidation.NormalizeOwnerKey(ownerKey), ct);
            if (portfolio is null) throw new KeyNotFoundException("Portfolio was not found.");
            if (portfolio.Status != PortfolioStatus.Active) throw new InvalidOperationException("Archived portfolios cannot receive cash movements.");

            var currentBalance = await db.PortfolioLedgerEntries
                .Where(x => x.PortfolioId == portfolioId)
                .SumAsync(x => (decimal?)x.AmountInr, ct) ?? 0m;
            var signedAmount = entryType == PortfolioLedgerEntryType.Withdrawal ? -request.AmountInr : request.AmountInr;
            var newBalance = currentBalance + signedAmount;
            if (entryType == PortfolioLedgerEntryType.Withdrawal && newBalance < 0m)
            {
                throw new InvalidOperationException("Withdrawal exceeds the portfolio cash balance.");
            }

            var entry = new PortfolioLedgerEntryEntity
            {
                EntryId = Guid.NewGuid(),
                PortfolioId = portfolioId,
                EntryType = entryType,
                AmountInr = signedAmount,
                BalanceAfterInr = newBalance,
                Reference = $"{entryType}:{Guid.NewGuid():N}",
                Notes = request.Notes?.Trim(),
                CreatedAtUtc = _clock.UtcNow,
                CreatedBy = PortfolioValidation.NormalizeOwnerKey(ownerKey)
            };
            db.PortfolioLedgerEntries.Add(entry);
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);

            return ToDomain(entry);
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task<PortfolioEntity?> GetOwnedEntityAsync(Guid portfolioId, string ownerKey, CancellationToken ct)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        return await db.Portfolios.AsNoTracking().FirstOrDefaultAsync(
            x => x.PortfolioId == portfolioId && x.OwnerKey == PortfolioValidation.NormalizeOwnerKey(ownerKey), ct);
    }

    private static Portfolio ToDomain(PortfolioEntity entity) => new(
        entity.PortfolioId, entity.OwnerKey, entity.Name, entity.Type, entity.Status,
        entity.CreatedAtUtc, entity.ArchivedAtUtc, entity.MaxRiskInr);

    private static PortfolioLedgerEntry ToDomain(PortfolioLedgerEntryEntity entity) => new(
        entity.EntryId, entity.PortfolioId, entity.EntryType, entity.AmountInr,
        entity.BalanceAfterInr, entity.Reference, entity.Notes, entity.CreatedAtUtc, entity.CreatedBy);

    private static string SelectionKey(string ownerKey, PortfolioType type) =>
        $"{PortfolioValidation.NormalizeOwnerKey(ownerKey)}:{type}";
}
