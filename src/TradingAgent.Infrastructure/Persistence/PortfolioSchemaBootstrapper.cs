using Microsoft.EntityFrameworkCore;

namespace TradingAgent.Infrastructure.Persistence;

public static class PortfolioSchemaBootstrapper
{
    public static async Task EnsureSchemaAsync(
        IDbContextFactory<TradingDbContext> factory,
        CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);

        await db.Database.ExecuteSqlRawAsync(
            """
            ALTER TABLE IF EXISTS trade_proposals ADD COLUMN IF NOT EXISTS "PortfolioId" uuid NULL;
            ALTER TABLE IF EXISTS order_audit_logs ADD COLUMN IF NOT EXISTS "PortfolioId" uuid NULL;
            ALTER TABLE IF EXISTS positions ADD COLUMN IF NOT EXISTS "PortfolioId" uuid NULL;
            ALTER TABLE IF EXISTS positions ADD COLUMN IF NOT EXISTS "BrokerExitFilledQuantity" integer NOT NULL DEFAULT 0;

            CREATE TABLE IF NOT EXISTS portfolios (
                "PortfolioId" uuid NOT NULL PRIMARY KEY,
                "OwnerKey" varchar(200) NOT NULL,
                "Name" varchar(100) NOT NULL,
                "Type" varchar(16) NOT NULL,
                "Status" varchar(16) NOT NULL,
                "CreatedAtUtc" timestamp with time zone NOT NULL,
                "ArchivedAtUtc" timestamp with time zone NULL,
                "MaxRiskInr" numeric(18,2) NOT NULL DEFAULT 0,
                "IsSelected" boolean NOT NULL DEFAULT false
            );

            ALTER TABLE IF EXISTS portfolios ADD COLUMN IF NOT EXISTS "PortfolioId" uuid NULL;
            ALTER TABLE IF EXISTS portfolios ADD COLUMN IF NOT EXISTS "OwnerKey" varchar(200) NOT NULL DEFAULT 'default';
            ALTER TABLE IF EXISTS portfolios ADD COLUMN IF NOT EXISTS "Name" varchar(100) NOT NULL DEFAULT '';
            ALTER TABLE IF EXISTS portfolios ADD COLUMN IF NOT EXISTS "Type" varchar(16) NOT NULL DEFAULT 'Paper';
            ALTER TABLE IF EXISTS portfolios ADD COLUMN IF NOT EXISTS "Status" varchar(16) NOT NULL DEFAULT 'Active';
            ALTER TABLE IF EXISTS portfolios ADD COLUMN IF NOT EXISTS "CreatedAtUtc" timestamp with time zone NOT NULL DEFAULT now();
            ALTER TABLE IF EXISTS portfolios ADD COLUMN IF NOT EXISTS "ArchivedAtUtc" timestamp with time zone NULL;
            ALTER TABLE IF EXISTS portfolios ADD COLUMN IF NOT EXISTS "MaxRiskInr" numeric(18,2) NOT NULL DEFAULT 0;
            ALTER TABLE IF EXISTS portfolios ADD COLUMN IF NOT EXISTS "IsSelected" boolean NOT NULL DEFAULT false;

            CREATE TABLE IF NOT EXISTS portfolio_ledger_entries (
                "EntryId" uuid NOT NULL PRIMARY KEY,
                "PortfolioId" uuid NOT NULL,
                "EntryType" varchar(24) NOT NULL,
                "AmountInr" numeric(18,2) NOT NULL,
                "BalanceAfterInr" numeric(18,2) NOT NULL,
                "Reference" varchar(200) NOT NULL,
                "Notes" text NULL,
                "CreatedAtUtc" timestamp with time zone NOT NULL,
                "CreatedBy" varchar(200) NOT NULL
            );

            ALTER TABLE IF EXISTS portfolio_ledger_entries ADD COLUMN IF NOT EXISTS "EntryId" uuid NULL;
            ALTER TABLE IF EXISTS portfolio_ledger_entries ADD COLUMN IF NOT EXISTS "PortfolioId" uuid NULL;
            ALTER TABLE IF EXISTS portfolio_ledger_entries ADD COLUMN IF NOT EXISTS "EntryType" varchar(24) NOT NULL DEFAULT 'Deposit';
            ALTER TABLE IF EXISTS portfolio_ledger_entries ADD COLUMN IF NOT EXISTS "AmountInr" numeric(18,2) NOT NULL DEFAULT 0;
            ALTER TABLE IF EXISTS portfolio_ledger_entries ADD COLUMN IF NOT EXISTS "BalanceAfterInr" numeric(18,2) NOT NULL DEFAULT 0;
            ALTER TABLE IF EXISTS portfolio_ledger_entries ADD COLUMN IF NOT EXISTS "Reference" varchar(200) NOT NULL DEFAULT '';
            ALTER TABLE IF EXISTS portfolio_ledger_entries ADD COLUMN IF NOT EXISTS "Notes" text NULL;
            ALTER TABLE IF EXISTS portfolio_ledger_entries ADD COLUMN IF NOT EXISTS "CreatedAtUtc" timestamp with time zone NOT NULL DEFAULT now();
            ALTER TABLE IF EXISTS portfolio_ledger_entries ADD COLUMN IF NOT EXISTS "CreatedBy" varchar(200) NOT NULL DEFAULT 'system';

            CREATE UNIQUE INDEX IF NOT EXISTS "IX_portfolios_OwnerKey_Name"
                ON portfolios ("OwnerKey", "Name");
            CREATE INDEX IF NOT EXISTS "IX_portfolios_OwnerKey_Status"
                ON portfolios ("OwnerKey", "Status");
            CREATE INDEX IF NOT EXISTS "IX_portfolio_ledger_entries_PortfolioId_CreatedAtUtc"
                ON portfolio_ledger_entries ("PortfolioId", "CreatedAtUtc");
            CREATE UNIQUE INDEX IF NOT EXISTS "IX_portfolio_ledger_entries_PortfolioId_Reference_EntryType"
                ON portfolio_ledger_entries ("PortfolioId", "Reference", "EntryType");
            CREATE INDEX IF NOT EXISTS "IX_trade_proposals_PortfolioId"
                ON trade_proposals ("PortfolioId");
            CREATE INDEX IF NOT EXISTS "IX_order_audit_logs_PortfolioId"
                ON order_audit_logs ("PortfolioId");
            CREATE INDEX IF NOT EXISTS "IX_positions_PortfolioId"
                ON positions ("PortfolioId");
            """, ct);
    }
}
