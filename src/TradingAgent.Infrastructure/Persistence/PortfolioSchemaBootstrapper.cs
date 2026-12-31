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
            ALTER TABLE IF EXISTS trade_proposals ADD COLUMN IF NOT EXISTS "AiApprovalMode" varchar(24) NOT NULL DEFAULT 'Disabled';
            ALTER TABLE IF EXISTS trade_proposals ADD COLUMN IF NOT EXISTS "AiCalibratedScore" numeric NOT NULL DEFAULT 0;
            ALTER TABLE IF EXISTS trade_proposals ADD COLUMN IF NOT EXISTS "AiMinimumScore" integer NOT NULL DEFAULT 0;
            ALTER TABLE IF EXISTS trade_proposals ADD COLUMN IF NOT EXISTS "AiApprovedForExecution" boolean NOT NULL DEFAULT true;
            ALTER TABLE IF EXISTS trade_proposals ADD COLUMN IF NOT EXISTS "AiUsedFallback" boolean NOT NULL DEFAULT false;
            ALTER TABLE IF EXISTS trade_proposals ADD COLUMN IF NOT EXISTS "AiAlignment" varchar(16) NOT NULL DEFAULT 'Unknown';
            ALTER TABLE IF EXISTS trade_proposals ADD COLUMN IF NOT EXISTS "AiDisagreement" boolean NOT NULL DEFAULT false;
            ALTER TABLE IF EXISTS trade_proposals ADD COLUMN IF NOT EXISTS "AiHistoricalSampleCount" integer NOT NULL DEFAULT 0;
            ALTER TABLE IF EXISTS trade_proposals ADD COLUMN IF NOT EXISTS "AiGateReason" text NULL;
            ALTER TABLE IF EXISTS trade_proposals ADD COLUMN IF NOT EXISTS "AiGateAllowed" boolean NOT NULL DEFAULT true;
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
            ALTER TABLE IF EXISTS portfolios ADD COLUMN IF NOT EXISTS "Type" varchar(16) NOT NULL DEFAULT 'Virtual';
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

            DO $$
            DECLARE
                col_name text;
            BEGIN
                IF EXISTS (SELECT 1 FROM information_schema.columns WHERE table_name = 'portfolios' AND column_name = 'owner_key') THEN
                    EXECUTE 'UPDATE portfolios SET "PortfolioId" = COALESCE("PortfolioId", portfolio_id), "OwnerKey" = COALESCE(NULLIF("OwnerKey", ''default''), owner_key, ''default''), "Name" = COALESCE(NULLIF("Name", ''''), name, ''''), "Type" = CASE WHEN "Type" IN (''Virtual'', ''Real'') THEN "Type" ELSE COALESCE(NULLIF(type, ''Paper''), ''Virtual'') END, "Status" = COALESCE("Status", status, ''Active''), "CreatedAtUtc" = COALESCE("CreatedAtUtc", created_at_utc, now()), "ArchivedAtUtc" = COALESCE("ArchivedAtUtc", archived_at_utc), "MaxRiskInr" = COALESCE("MaxRiskInr", max_risk_inr, 0)';
                END IF;
                UPDATE portfolios SET "Type" = 'Virtual' WHERE "Type" NOT IN ('Virtual', 'Real');
                FOR col_name IN
                    SELECT column_name FROM information_schema.columns
                    WHERE table_name = 'portfolios'
                      AND column_name IN ('portfolio_id','owner_key','name','type','status','created_at_utc','max_risk_inr')
                      AND is_nullable = 'NO'
                LOOP
                    EXECUTE format('ALTER TABLE portfolios ALTER COLUMN %I DROP NOT NULL', col_name);
                END LOOP;

                IF EXISTS (SELECT 1 FROM information_schema.columns WHERE table_name = 'portfolio_ledger_entries' AND column_name = 'entry_id') THEN
                    EXECUTE 'UPDATE portfolio_ledger_entries SET "EntryId" = COALESCE("EntryId", entry_id), "PortfolioId" = COALESCE("PortfolioId", portfolio_id), "EntryType" = COALESCE("EntryType", entry_type, ''Deposit''), "AmountInr" = COALESCE("AmountInr", amount_inr, 0), "BalanceAfterInr" = COALESCE("BalanceAfterInr", balance_after_inr, 0), "Reference" = COALESCE(NULLIF("Reference", ''''), reference, ''''), "Notes" = COALESCE("Notes", notes), "CreatedAtUtc" = COALESCE("CreatedAtUtc", created_at_utc, now()), "CreatedBy" = COALESCE("CreatedBy", created_by, ''system'')';
                END IF;
                FOR col_name IN
                    SELECT column_name FROM information_schema.columns
                    WHERE table_name = 'portfolio_ledger_entries'
                      AND column_name IN ('entry_id','portfolio_id','entry_type','amount_inr','balance_after_inr','reference','created_at_utc','created_by')
                      AND is_nullable = 'NO'
                LOOP
                    EXECUTE format('ALTER TABLE portfolio_ledger_entries ALTER COLUMN %I DROP NOT NULL', col_name);
                END LOOP;
            END $$;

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
