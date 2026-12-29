using TradingAgent.Domain.Enums;

namespace TradingAgent.Domain.Models;

public sealed record Portfolio(
    Guid PortfolioId,
    string OwnerKey,
    string Name,
    PortfolioType Type,
    PortfolioStatus Status,
    DateTime CreatedAtUtc,
    DateTime? ArchivedAtUtc = null,
    decimal MaxRiskInr = 0m);

public sealed record PortfolioLedgerEntry(
    Guid EntryId,
    Guid PortfolioId,
    PortfolioLedgerEntryType EntryType,
    decimal AmountInr,
    decimal BalanceAfterInr,
    string Reference,
    string? Notes,
    DateTime CreatedAtUtc,
    string CreatedBy);

public sealed record PortfolioSummary(
    Guid PortfolioId,
    string Name,
    PortfolioType Type,
    PortfolioStatus Status,
    decimal DepositedInr,
    decimal WithdrawnInr,
    decimal CashBalanceInr,
    decimal OpenExposureInr,
    decimal RealizedPnlInr,
    decimal UnrealizedPnlInr,
    decimal EquityInr,
    decimal AvailableBuyingPowerInr,
    decimal PortfolioRiskCapInr,
    DateTime CalculatedAtUtc)
{
    public decimal TotalPnlInr => RealizedPnlInr + UnrealizedPnlInr;
}

public sealed record PortfolioTradeAllocation(
    Guid PortfolioId,
    Guid? ProposalId,
    Guid? PositionId,
    decimal ReservedAmountInr,
    DateTime CreatedAtUtc);

public static class PortfolioValidation
{
    public static string NormalizeOwnerKey(string? ownerKey) =>
        string.IsNullOrWhiteSpace(ownerKey) ? "default" : ownerKey.Trim();

    public static string ValidateName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "Portfolio name is required.";
        if (name.Trim().Length > 100) return "Portfolio name must be 100 characters or fewer.";
        return string.Empty;
    }

    public static string ValidateFundingAmount(decimal amountInr)
    {
        if (amountInr <= 0m) return "Funding amount must be greater than zero.";
        if (amountInr != decimal.Round(amountInr, 2)) return "Funding amount supports at most two decimal places.";
        return string.Empty;
    }
}

public sealed record CreatePortfolioRequest(string Name, PortfolioType Type);
public sealed record PortfolioCashMovementRequest(decimal AmountInr, string? Notes = null);
public sealed record PortfolioRiskLimitRequest(decimal MaxRiskInr);
