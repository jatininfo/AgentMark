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
            ALTER TABLE trade_proposals ADD COLUMN IF NOT EXISTS portfolio_id uuid;
            ALTER TABLE order_audit_logs ADD COLUMN IF NOT EXISTS portfolio_id uuid;
            ALTER TABLE positions ADD COLUMN IF NOT EXISTS portfolio_id uuid;
            ALTER TABLE positions ADD COLUMN IF NOT EXISTS broker_exit_filled_quantity integer NOT NULL DEFAULT 0;

            CREATE TABLE IF NOT EXISTS portfolios (
                portfolio_id uuid NOT NULL PRIMARY KEY,
                owner_key varchar(200) NOT NULL,
                name varchar(100) NOT NULL,
                type varchar(16) NOT NULL,
                status varchar(16) NOT NULL,
                created_at_utc timestamp with time zone NOT NULL,
                archived_at_utc timestamp with time zone NULL,
                max_risk_inr numeric(18,2) NOT NULL DEFAULT 0
            );

            CREATE TABLE IF NOT EXISTS portfolio_ledger_entries (
                entry_id uuid NOT NULL PRIMARY KEY,
                portfolio_id uuid NOT NULL,
                entry_type varchar(24) NOT NULL,
                amount_inr numeric(18,2) NOT NULL,
                balance_after_inr numeric(18,2) NOT NULL,
                reference varchar(200) NOT NULL,
                notes text NULL,
                created_at_utc timestamp with time zone NOT NULL,
                created_by varchar(200) NOT NULL
            );

            CREATE UNIQUE INDEX IF NOT EXISTS ix_portfolios_owner_name
                ON portfolios (owner_key, name);
            CREATE INDEX IF NOT EXISTS ix_portfolios_owner_status
                ON portfolios (owner_key, status);
            CREATE INDEX IF NOT EXISTS ix_portfolio_ledger_portfolio_created
                ON portfolio_ledger_entries (portfolio_id, created_at_utc);
            CREATE UNIQUE INDEX IF NOT EXISTS ix_portfolio_ledger_reference_type
                ON portfolio_ledger_entries (portfolio_id, reference, entry_type);
            CREATE INDEX IF NOT EXISTS ix_trade_proposals_portfolio
                ON trade_proposals (portfolio_id);
            CREATE INDEX IF NOT EXISTS ix_order_audit_logs_portfolio
                ON order_audit_logs (portfolio_id);
            CREATE INDEX IF NOT EXISTS ix_positions_portfolio
                ON positions (portfolio_id);
            """, ct);
    }
}
