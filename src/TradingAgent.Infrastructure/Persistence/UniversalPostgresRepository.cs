using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using TradingAgent.Domain.Time;
using TradingAgent.Domain.Universal;

namespace TradingAgent.Infrastructure.Persistence;

public sealed class ScannerRunEntity
{
    public Guid RunId { get; set; }
    public string ScannerId { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string SessionDateIst { get; set; } = string.Empty;
    public string RuleVersion { get; set; } = "1.0.0";
    public string ConfigVersion { get; set; } = "v1";
    public string Status { get; set; } = string.Empty;
    public int CandidatesFound { get; set; }
    public int CandidatesRejected { get; set; }
    public DateTime StartedAtUtc { get; set; }
    public DateTime CompletedAtUtc { get; set; }
    public string TriggerSource { get; set; } = "manual";
    public string TraceId { get; set; } = string.Empty;
    public string QualityIssuesJson { get; set; } = "[]";
    public string? SummaryJson { get; set; }
}

public sealed class ScannerCandidateEntity
{
    public Guid CandidateId { get; set; }
    public Guid RunId { get; set; }
    public string ScannerId { get; set; } = string.Empty;
    public string SessionDateIst { get; set; } = string.Empty;
    public string InstrumentId { get; set; } = string.Empty;
    public string Symbol { get; set; } = string.Empty;
    public string Direction { get; set; } = string.Empty;
    public decimal? ReferencePrice { get; set; }
    public decimal? StopLoss { get; set; }
    public decimal? Target1 { get; set; }
    public decimal? RewardRisk { get; set; }
    public decimal CombinedScore { get; set; }
    public string Stage { get; set; } = string.Empty;
    public string TradeDecision { get; set; } = string.Empty;
    public string Quality { get; set; } = string.Empty;
    public string Provider { get; set; } = string.Empty;
    public DateTime DataTimestampUtc { get; set; }
    public string PayloadJson { get; set; } = "{}";
}

public sealed class NewsEventEntity
{
    public Guid EventId { get; set; }
    public string ContentHash { get; set; } = string.Empty;
    public string Headline { get; set; } = string.Empty;
    public string Source { get; set; } = string.Empty;
    public string? Url { get; set; }
    public string? Excerpt { get; set; }
    public string Geography { get; set; } = string.Empty;
    public string Category { get; set; } = string.Empty;
    public string Severity { get; set; } = string.Empty;
    public decimal CredibilityScore { get; set; }
    public decimal SentimentScore { get; set; }
    public decimal IndiaSensitivityScore { get; set; }
    public string VerificationStatus { get; set; } = string.Empty;
    public string PayloadJson { get; set; } = "{}";
    public DateTime PublishedAtUtc { get; set; }
    public DateTime IngestedAtUtc { get; set; }
}

public sealed class MarketSnapshotEntity
{
    public Guid SnapshotId { get; set; }
    public string Kind { get; set; } = string.Empty; // MACRO, FII_DII, BREADTH, SECTORS
    public string SessionDateIst { get; set; } = string.Empty;
    public string Provider { get; set; } = string.Empty;
    public string Quality { get; set; } = string.Empty;
    public string PayloadJson { get; set; } = "{}";
    public DateTime CapturedAtUtc { get; set; }
}

public sealed class WatchlistEntity
{
    public Guid WatchlistId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public DateTime CreatedAtUtc { get; set; }
    public DateTime UpdatedAtUtc { get; set; }
}

public sealed class WatchlistItemEntity
{
    public Guid ItemId { get; set; }
    public Guid WatchlistId { get; set; }
    public string Symbol { get; set; } = string.Empty;
    public string ScannerId { get; set; } = string.Empty;
    public string Direction { get; set; } = "LONG";
    public decimal ReferencePrice { get; set; }
    public decimal? CurrentPrice { get; set; }
    public decimal? StopLoss { get; set; }
    public decimal? Target1 { get; set; }
    public decimal? OriginalScore { get; set; }
    public decimal? LatestScore { get; set; }
    public string Stage { get; set; } = "Watch";
    public decimal? ReturnPct { get; set; }
    public decimal? NiftyRelativeReturnPct { get; set; }
    public decimal? MaxFavourableExcursionPct { get; set; }
    public decimal? MaxAdverseExcursionPct { get; set; }
    public string? InvalidationReason { get; set; }
    public string Provider { get; set; } = string.Empty;
    public DateTime FirstRecommendedAtUtc { get; set; }
    public DateTime LastUpdatedAtUtc { get; set; }
}

public sealed class BacktestRunEntity
{
    public Guid BacktestId { get; set; }
    public string ScannerId { get; set; } = string.Empty;
    public string Symbol { get; set; } = string.Empty;
    public string PayloadJson { get; set; } = "{}";
    public DateTime ExecutedAtUtc { get; set; }
}

/// <summary>
/// Idempotent schema bootstrapper so existing PostgreSQL volumes created before the Universal Market Engine
/// extension automatically gain all new tables without dropping or altering existing TradingAgent tables.
/// </summary>
public static class UniversalSchemaBootstrapper
{
    public static async Task EnsureTablesCreatedAsync(IDbContextFactory<TradingDbContext> factory, CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        const string sql = """
            ALTER TABLE IF EXISTS strategy_signal_logs ADD COLUMN IF NOT EXISTS "GateStage" varchar(32) NOT NULL DEFAULT 'SIGNAL';
            ALTER TABLE IF EXISTS strategy_signal_logs ADD COLUMN IF NOT EXISTS "ExecutionMode" varchar(16) NOT NULL DEFAULT 'PAPER';
            ALTER TABLE IF EXISTS strategy_signal_logs ADD COLUMN IF NOT EXISTS "SessionVwap" numeric NOT NULL DEFAULT 0;
            ALTER TABLE IF EXISTS strategy_signal_logs ADD COLUMN IF NOT EXISTS "Ema20" numeric NOT NULL DEFAULT 0;
            ALTER TABLE IF EXISTS strategy_signal_logs ADD COLUMN IF NOT EXISTS "SqueezeBarsCount" integer NOT NULL DEFAULT 0;
            ALTER TABLE IF EXISTS strategy_signal_logs ADD COLUMN IF NOT EXISTS "CandleClosePosition" numeric NOT NULL DEFAULT 0;
            ALTER TABLE IF EXISTS strategy_signal_logs ADD COLUMN IF NOT EXISTS "Atr5m" numeric NOT NULL DEFAULT 0;
            ALTER TABLE IF EXISTS strategy_signal_logs ADD COLUMN IF NOT EXISTS "ProposalId" uuid NULL;
            ALTER TABLE IF EXISTS strategy_signal_logs ADD COLUMN IF NOT EXISTS "ExecutePrice" numeric NOT NULL DEFAULT 0;
            ALTER TABLE IF EXISTS strategy_signal_logs ADD COLUMN IF NOT EXISTS "StopLossPrice" numeric NOT NULL DEFAULT 0;
            ALTER TABLE IF EXISTS strategy_signal_logs ADD COLUMN IF NOT EXISTS "TargetPrice" numeric NOT NULL DEFAULT 0;
            ALTER TABLE IF EXISTS strategy_signal_logs ADD COLUMN IF NOT EXISTS "RiskRewardRatio" numeric NOT NULL DEFAULT 0;
            CREATE INDEX IF NOT EXISTS "IX_strategy_signal_logs_StrategyName_RecordedAtUtc" ON strategy_signal_logs ("StrategyName", "RecordedAtUtc");
            CREATE INDEX IF NOT EXISTS "IX_strategy_signal_logs_GateStage" ON strategy_signal_logs ("GateStage");

            ALTER TABLE IF EXISTS positions ADD COLUMN IF NOT EXISTS "StrategyName" varchar(64) NOT NULL DEFAULT 'VSqueezeOptionStrategy';
            ALTER TABLE IF EXISTS positions ADD COLUMN IF NOT EXISTS "ExecutionMode" varchar(16) NOT NULL DEFAULT 'PAPER';
            ALTER TABLE IF EXISTS positions ADD COLUMN IF NOT EXISTS "MaxFavorableExcursionPct" numeric NOT NULL DEFAULT 0;
            ALTER TABLE IF EXISTS positions ADD COLUMN IF NOT EXISTS "MaxAdverseExcursionPct" numeric NOT NULL DEFAULT 0;
            ALTER TABLE IF EXISTS positions ADD COLUMN IF NOT EXISTS "MaxRiskInr" numeric NOT NULL DEFAULT 0;
            ALTER TABLE IF EXISTS positions ADD COLUMN IF NOT EXISTS "PortfolioId" uuid NULL;
            ALTER TABLE IF EXISTS positions ADD COLUMN IF NOT EXISTS "BrokerExitFilledQuantity" integer NOT NULL DEFAULT 0;
            CREATE INDEX IF NOT EXISTS "IX_positions_StrategyName" ON positions ("StrategyName");
            CREATE INDEX IF NOT EXISTS "IX_positions_PortfolioId" ON positions ("PortfolioId");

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
            CREATE INDEX IF NOT EXISTS "IX_trade_proposals_PortfolioId" ON trade_proposals ("PortfolioId");

            ALTER TABLE IF EXISTS order_audit_logs ADD COLUMN IF NOT EXISTS "PortfolioId" uuid NULL;
            CREATE INDEX IF NOT EXISTS "IX_order_audit_logs_PortfolioId" ON order_audit_logs ("PortfolioId");

            CREATE TABLE IF NOT EXISTS ume_scanner_runs (
                run_id uuid PRIMARY KEY,
                scanner_id varchar(64) NOT NULL,
                display_name varchar(128) NOT NULL,
                session_date_ist varchar(16) NOT NULL,
                rule_version varchar(32) NOT NULL,
                config_version varchar(32) NOT NULL,
                status varchar(32) NOT NULL,
                candidates_found int NOT NULL,
                candidates_rejected int NOT NULL,
                started_at_utc timestamptz NOT NULL,
                completed_at_utc timestamptz NOT NULL,
                trigger_source varchar(32) NOT NULL,
                trace_id varchar(64) NOT NULL,
                quality_issues_json jsonb NOT NULL,
                summary_json jsonb NULL
            );
            CREATE INDEX IF NOT EXISTS ix_ume_scanner_runs_scanner_time ON ume_scanner_runs (scanner_id, started_at_utc DESC);

            CREATE TABLE IF NOT EXISTS ume_scanner_candidates (
                candidate_id uuid PRIMARY KEY,
                run_id uuid NOT NULL,
                scanner_id varchar(64) NOT NULL,
                session_date_ist varchar(16) NOT NULL,
                instrument_id varchar(64) NOT NULL,
                symbol varchar(64) NOT NULL,
                direction varchar(24) NOT NULL,
                reference_price numeric NULL,
                stop_loss numeric NULL,
                target1 numeric NULL,
                reward_risk numeric NULL,
                combined_score numeric NOT NULL,
                stage varchar(32) NOT NULL,
                trade_decision varchar(40) NOT NULL,
                quality varchar(24) NOT NULL,
                provider varchar(64) NOT NULL,
                data_timestamp_utc timestamptz NOT NULL,
                payload_json jsonb NOT NULL
            );
            CREATE INDEX IF NOT EXISTS ix_ume_candidates_run ON ume_scanner_candidates (run_id);
            CREATE INDEX IF NOT EXISTS ix_ume_candidates_scanner_time ON ume_scanner_candidates (scanner_id, data_timestamp_utc DESC);

            CREATE TABLE IF NOT EXISTS ume_news_events (
                event_id uuid PRIMARY KEY,
                content_hash varchar(64) NOT NULL UNIQUE,
                headline text NOT NULL,
                source varchar(128) NOT NULL,
                url text NULL,
                excerpt text NULL,
                geography varchar(64) NOT NULL,
                category varchar(64) NOT NULL,
                severity varchar(24) NOT NULL,
                credibility_score numeric NOT NULL,
                sentiment_score numeric NOT NULL,
                india_sensitivity_score numeric NOT NULL,
                verification_status varchar(24) NOT NULL,
                payload_json jsonb NOT NULL,
                published_at_utc timestamptz NOT NULL,
                ingested_at_utc timestamptz NOT NULL
            );
            CREATE INDEX IF NOT EXISTS ix_ume_news_pub ON ume_news_events (published_at_utc DESC);

            CREATE TABLE IF NOT EXISTS ume_market_snapshots (
                snapshot_id uuid PRIMARY KEY,
                kind varchar(32) NOT NULL,
                session_date_ist varchar(16) NOT NULL,
                provider varchar(128) NOT NULL,
                quality varchar(24) NOT NULL,
                payload_json jsonb NOT NULL,
                captured_at_utc timestamptz NOT NULL
            );
            CREATE INDEX IF NOT EXISTS ix_ume_snapshots_kind_time ON ume_market_snapshots (kind, captured_at_utc DESC);

            CREATE TABLE IF NOT EXISTS ume_watchlists (
                watchlist_id uuid PRIMARY KEY,
                name varchar(128) NOT NULL,
                description text NOT NULL,
                created_at_utc timestamptz NOT NULL,
                updated_at_utc timestamptz NOT NULL
            );

            CREATE TABLE IF NOT EXISTS ume_watchlist_items (
                item_id uuid PRIMARY KEY,
                watchlist_id uuid NOT NULL REFERENCES ume_watchlists(watchlist_id) ON DELETE CASCADE,
                symbol varchar(64) NOT NULL,
                scanner_id varchar(64) NOT NULL,
                direction varchar(24) NOT NULL,
                reference_price numeric NOT NULL,
                current_price numeric NULL,
                stop_loss numeric NULL,
                target1 numeric NULL,
                original_score numeric NULL,
                latest_score numeric NULL,
                stage varchar(32) NOT NULL,
                return_pct numeric NULL,
                nifty_relative_return_pct numeric NULL,
                max_favourable_excursion_pct numeric NULL,
                max_adverse_excursion_pct numeric NULL,
                invalidation_reason text NULL,
                provider varchar(64) NOT NULL,
                first_recommended_at_utc timestamptz NOT NULL,
                last_updated_at_utc timestamptz NOT NULL
            );
            CREATE INDEX IF NOT EXISTS ix_ume_wl_items_wl ON ume_watchlist_items (watchlist_id);

            CREATE TABLE IF NOT EXISTS ume_backtest_runs (
                backtest_id uuid PRIMARY KEY,
                scanner_id varchar(64) NOT NULL,
                symbol varchar(64) NOT NULL,
                payload_json jsonb NOT NULL,
                executed_at_utc timestamptz NOT NULL
            );
            CREATE INDEX IF NOT EXISTS ix_ume_bt_time ON ume_backtest_runs (executed_at_utc DESC);

            CREATE TABLE IF NOT EXISTS ume_baskets (
                basket_id uuid PRIMARY KEY,
                name varchar(128) NOT NULL,
                description text NOT NULL,
                created_at_utc timestamptz NOT NULL,
                updated_at_utc timestamptz NOT NULL
            );

            CREATE TABLE IF NOT EXISTS ume_basket_items (
                item_id uuid PRIMARY KEY,
                basket_id uuid NOT NULL REFERENCES ume_baskets(basket_id) ON DELETE CASCADE,
                symbol varchar(64) NOT NULL,
                security_id varchar(64) NOT NULL,
                exchange_segment varchar(32) NOT NULL,
                display_name varchar(128) NOT NULL,
                added_at_utc timestamptz NOT NULL
            );
            CREATE UNIQUE INDEX IF NOT EXISTS ix_ume_basket_items_unique ON ume_basket_items (basket_id, symbol);
            """;

        await db.Database.ExecuteSqlRawAsync(sql, ct);
    }
}

/// <summary>
/// PostgreSQL repository implementing IUniversalRepository using Npgsql ADO/EF Raw SQL
/// against the additive ume_* tables (leaving existing TradingDbContext tables untouched).
/// </summary>
public sealed class PostgresUniversalRepository : IUniversalRepository
{
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);
    private readonly IDbContextFactory<TradingDbContext> _factory;
    private readonly IClock _clock;

    public PostgresUniversalRepository(IDbContextFactory<TradingDbContext> factory, IClock clock)
    {
        _factory = factory;
        _clock = clock;
    }

    public async Task SaveScannerRunAsync(ScannerRunRecord run, CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        var issuesJson = JsonSerializer.Serialize(run.DataQualityIssues, JsonOpts);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO ume_scanner_runs (
                run_id, scanner_id, display_name, session_date_ist, rule_version, config_version, status,
                candidates_found, candidates_rejected, started_at_utc, completed_at_utc, trigger_source,
                trace_id, quality_issues_json, summary_json
            ) VALUES (
                {run.RunId}, {run.ScannerId}, {run.DisplayName}, {run.SessionDateIst.ToString("yyyy-MM-dd")},
                {run.RuleVersion}, {run.ConfigVersion}, {run.Status.ToString()}, {run.CandidatesFound},
                {run.CandidatesRejected}, {run.StartedAtUtc.UtcDateTime}, {run.CompletedAtUtc.UtcDateTime},
                {run.TriggerSource}, {run.TraceId}, CAST({issuesJson} AS jsonb),
                CAST({run.SummaryJson} AS jsonb)
            ) ON CONFLICT (run_id) DO UPDATE SET status = EXCLUDED.status, completed_at_utc = EXCLUDED.completed_at_utc;
            """, ct);

        foreach (var c in run.Candidates)
        {
            var payload = JsonSerializer.Serialize(c, JsonOpts);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO ume_scanner_candidates (
                    candidate_id, run_id, scanner_id, session_date_ist, instrument_id, symbol, direction,
                    reference_price, stop_loss, target1, reward_risk, combined_score, stage, trade_decision,
                    quality, provider, data_timestamp_utc, payload_json
                ) VALUES (
                    {c.CandidateId}, {run.RunId}, {run.ScannerId}, {run.SessionDateIst.ToString("yyyy-MM-dd")},
                    {c.InstrumentId}, {c.Symbol}, {c.Direction}, {c.ReferencePrice}, {c.StopLoss}, {c.Target1},
                    {c.RewardRisk}, {c.Score.CombinedScore}, {c.Stage.ToString()}, {c.TradeDecision},
                    {c.Quality.ToString()}, {c.Provider}, {c.DataTimestampUtc.UtcDateTime}, CAST({payload} AS jsonb)
                ) ON CONFLICT (candidate_id) DO NOTHING;
                """, ct);
        }
    }

    public async Task<IReadOnlyList<ScannerRunRecord>> GetScannerRunsAsync(string? scannerId = null, int limit = 30, CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        var conn = db.Database.GetDbConnection();
        if (conn.State != System.Data.ConnectionState.Open) await conn.OpenAsync(ct);

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = string.IsNullOrWhiteSpace(scannerId)
            ? $"SELECT run_id, scanner_id, display_name, session_date_ist, rule_version, config_version, status, candidates_found, candidates_rejected, started_at_utc, completed_at_utc, trigger_source, trace_id, quality_issues_json::text, summary_json::text FROM ume_scanner_runs ORDER BY started_at_utc DESC LIMIT {Math.Clamp(limit, 1, 100)}"
            : "SELECT run_id, scanner_id, display_name, session_date_ist, rule_version, config_version, status, candidates_found, candidates_rejected, started_at_utc, completed_at_utc, trigger_source, trace_id, quality_issues_json::text, summary_json::text FROM ume_scanner_runs WHERE scanner_id = @sid ORDER BY started_at_utc DESC LIMIT @lim";
        if (!string.IsNullOrWhiteSpace(scannerId))
        {
            var p1 = cmd.CreateParameter(); p1.ParameterName = "sid"; p1.Value = scannerId; cmd.Parameters.Add(p1);
            var p2 = cmd.CreateParameter(); p2.ParameterName = "lim"; p2.Value = Math.Clamp(limit, 1, 100); cmd.Parameters.Add(p2);
        }

        var list = new List<ScannerRunRecord>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            var issues = JsonSerializer.Deserialize<List<DataQualityIssue>>(reader.GetString(13), JsonOpts) ?? [];
            Enum.TryParse<ScannerRunStatus>(reader.GetString(6), true, out var status);
            DateOnly.TryParse(reader.GetString(3), out var sess);
            list.Add(new ScannerRunRecord(
                reader.GetGuid(0), reader.GetString(1), reader.GetString(2), sess,
                reader.GetString(4), reader.GetString(5), status, reader.GetInt32(7), reader.GetInt32(8),
                new DateTimeOffset(DateTime.SpecifyKind(reader.GetDateTime(9), DateTimeKind.Utc)),
                new DateTimeOffset(DateTime.SpecifyKind(reader.GetDateTime(10), DateTimeKind.Utc)),
                reader.GetString(11), reader.GetString(12), issues, [], reader.IsDBNull(14) ? null : reader.GetString(14)));
        }
        return list;
    }

    public async Task<ScannerRunRecord?> GetScannerRunByIdAsync(Guid runId, CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        var conn = db.Database.GetDbConnection();
        if (conn.State != System.Data.ConnectionState.Open) await conn.OpenAsync(ct);

        ScannerRunRecord? header = null;
        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT run_id, scanner_id, display_name, session_date_ist, rule_version, config_version, status, candidates_found, candidates_rejected, started_at_utc, completed_at_utc, trigger_source, trace_id, quality_issues_json::text, summary_json::text FROM ume_scanner_runs WHERE run_id = @id";
            var p = cmd.CreateParameter(); p.ParameterName = "id"; p.Value = runId; cmd.Parameters.Add(p);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            if (await r.ReadAsync(ct))
            {
                var issues = JsonSerializer.Deserialize<List<DataQualityIssue>>(r.GetString(13), JsonOpts) ?? [];
                Enum.TryParse<ScannerRunStatus>(r.GetString(6), true, out var status);
                DateOnly.TryParse(r.GetString(3), out var sess);
                header = new ScannerRunRecord(
                    r.GetGuid(0), r.GetString(1), r.GetString(2), sess, r.GetString(4), r.GetString(5),
                    status, r.GetInt32(7), r.GetInt32(8),
                    new DateTimeOffset(DateTime.SpecifyKind(r.GetDateTime(9), DateTimeKind.Utc)),
                    new DateTimeOffset(DateTime.SpecifyKind(r.GetDateTime(10), DateTimeKind.Utc)),
                    r.GetString(11), r.GetString(12), issues, [], r.IsDBNull(14) ? null : r.GetString(14));
            }
        }
        if (header is null) return null;

        var candidates = new List<ScannerCandidateResult>();
        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT payload_json::text FROM ume_scanner_candidates WHERE run_id = @id ORDER BY combined_score DESC";
            var p = cmd.CreateParameter(); p.ParameterName = "id"; p.Value = runId; cmd.Parameters.Add(p);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                var item = JsonSerializer.Deserialize<ScannerCandidateResult>(r.GetString(0), JsonOpts);
                if (item is not null) candidates.Add(item);
            }
        }
        return header with { Candidates = candidates };
    }

    public async Task<ScannerCandidateResult?> GetCandidateByIdAsync(Guid candidateId, CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        var conn = db.Database.GetDbConnection();
        if (conn.State != System.Data.ConnectionState.Open) await conn.OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT payload_json::text FROM ume_scanner_candidates WHERE candidate_id = @id";
        var p = cmd.CreateParameter(); p.ParameterName = "id"; p.Value = candidateId; cmd.Parameters.Add(p);
        var raw = await cmd.ExecuteScalarAsync(ct) as string;
        return raw is null ? null : JsonSerializer.Deserialize<ScannerCandidateResult>(raw, JsonOpts);
    }

    public async Task<IReadOnlyList<(Guid RunId, string ScannerId, DateOnly SessionDateIst, ScannerCandidateResult Candidate)>> GetCandidatesByScannerAsync(string scannerId, int limit = 50, CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        var conn = db.Database.GetDbConnection();
        if (conn.State != System.Data.ConnectionState.Open) await conn.OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT run_id, scanner_id, session_date_ist, payload_json::text FROM ume_scanner_candidates WHERE scanner_id = @sid ORDER BY data_timestamp_utc DESC, combined_score DESC LIMIT @lim";
        var p1 = cmd.CreateParameter(); p1.ParameterName = "sid"; p1.Value = scannerId; cmd.Parameters.Add(p1);
        var p2 = cmd.CreateParameter(); p2.ParameterName = "lim"; p2.Value = Math.Clamp(limit, 1, 200); cmd.Parameters.Add(p2);

        var list = new List<(Guid, string, DateOnly, ScannerCandidateResult)>();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            var c = JsonSerializer.Deserialize<ScannerCandidateResult>(r.GetString(3), JsonOpts);
            if (c is null) continue;
            DateOnly.TryParse(r.GetString(2), out var sess);
            list.Add((r.GetGuid(0), r.GetString(1), sess, c));
        }
        return list;
    }

    public async Task SaveNewsItemsAsync(IReadOnlyList<NewsIntelligenceItem> items, CancellationToken ct = default)
    {
        if (items.Count == 0) return;
        await using var db = await _factory.CreateDbContextAsync(ct);
        foreach (var n in items)
        {
            var payload = JsonSerializer.Serialize(n, JsonOpts);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO ume_news_events (
                    event_id, content_hash, headline, source, url, excerpt, geography, category,
                    severity, credibility_score, sentiment_score, india_sensitivity_score,
                    verification_status, payload_json, published_at_utc, ingested_at_utc
                ) VALUES (
                    {n.EventId}, {n.ContentHash}, {n.Headline}, {n.Source}, {n.Url}, {n.Excerpt},
                    {n.Geography}, {n.Category}, {n.Severity.ToString()}, {n.CredibilityScore},
                    {n.SentimentScore}, {n.IndiaSensitivityScore}, {n.VerificationStatus.ToString()},
                    CAST({payload} AS jsonb), {n.PublishedAtUtc.UtcDateTime}, {n.IngestedAtUtc.UtcDateTime}
                ) ON CONFLICT (content_hash) DO NOTHING;
                """, ct);
        }
    }

    public async Task<IReadOnlyList<NewsIntelligenceItem>> GetNewsAsync(string? category = null, string? geography = null, int limit = 60, CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        var conn = db.Database.GetDbConnection();
        if (conn.State != System.Data.ConnectionState.Open) await conn.OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        var where = new List<string>();
        if (!string.IsNullOrWhiteSpace(category)) { where.Add("category = @cat"); var p = cmd.CreateParameter(); p.ParameterName = "cat"; p.Value = category; cmd.Parameters.Add(p); }
        if (!string.IsNullOrWhiteSpace(geography)) { where.Add("geography = @geo"); var p = cmd.CreateParameter(); p.ParameterName = "geo"; p.Value = geography; cmd.Parameters.Add(p); }
        var clause = where.Count > 0 ? "WHERE " + string.Join(" AND ", where) : string.Empty;
        cmd.CommandText = $"SELECT payload_json::text FROM ume_news_events {clause} ORDER BY published_at_utc DESC LIMIT {Math.Clamp(limit, 1, 200)}";

        var list = new List<NewsIntelligenceItem>();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            var item = JsonSerializer.Deserialize<NewsIntelligenceItem>(r.GetString(0), JsonOpts);
            if (item is not null) list.Add(item);
        }
        return list;
    }

    public Task SaveMacroSnapshotAsync(MacroSnapshot s, CancellationToken ct = default) =>
        SaveSnapshotAsync("MACRO", s.CapturedAtUtc.ToString("yyyy-MM-dd"), s.Provider, s.Quality, s, s.CapturedAtUtc, ct);

    public Task<MacroSnapshot?> GetLatestMacroSnapshotAsync(CancellationToken ct = default) =>
        GetLatestSnapshotAsync<MacroSnapshot>("MACRO", ct);

    public Task SaveFiiDiiSnapshotAsync(FiiDiiSnapshot s, CancellationToken ct = default) =>
        SaveSnapshotAsync("FII_DII", s.SessionDateIst.ToString("yyyy-MM-dd"), s.Provider, s.Quality, s, s.CapturedAtUtc, ct);

    public async Task<IReadOnlyList<FiiDiiSnapshot>> GetRecentFiiDiiAsync(int limit = 15, CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        var conn = db.Database.GetDbConnection();
        if (conn.State != System.Data.ConnectionState.Open) await conn.OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = $"SELECT payload_json::text FROM ume_market_snapshots WHERE kind = 'FII_DII' ORDER BY captured_at_utc DESC LIMIT {Math.Clamp(limit, 1, 60)}";
        var list = new List<FiiDiiSnapshot>();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            var x = JsonSerializer.Deserialize<FiiDiiSnapshot>(r.GetString(0), JsonOpts);
            if (x is not null) list.Add(x);
        }
        return list;
    }

    public Task SaveBreadthSnapshotAsync(MarketBreadthSnapshot s, CancellationToken ct = default) =>
        SaveSnapshotAsync("BREADTH", s.SessionDateIst.ToString("yyyy-MM-dd"), s.Provider, s.Quality, s, s.CapturedAtUtc, ct);

    public Task<MarketBreadthSnapshot?> GetLatestBreadthAsync(CancellationToken ct = default) =>
        GetLatestSnapshotAsync<MarketBreadthSnapshot>("BREADTH", ct);

    public Task SaveSectorSnapshotsAsync(IReadOnlyList<SectorSnapshot> sectors, CancellationToken ct = default) =>
        sectors.Count == 0 ? Task.CompletedTask
            : SaveSnapshotAsync("SECTORS", sectors[0].CapturedAtUtc.ToString("yyyy-MM-dd"), sectors[0].Provider, sectors[0].Quality, sectors, sectors[0].CapturedAtUtc, ct);

    public async Task<IReadOnlyList<SectorSnapshot>> GetLatestSectorsAsync(CancellationToken ct = default) =>
        await GetLatestSnapshotAsync<List<SectorSnapshot>>("SECTORS", ct) ?? [];

    private async Task SaveSnapshotAsync<T>(string kind, string sess, string provider, DataQualityStatus q, T payloadObj, DateTimeOffset cap, CancellationToken ct)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        var json = JsonSerializer.Serialize(payloadObj, JsonOpts);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO ume_market_snapshots (snapshot_id, kind, session_date_ist, provider, quality, payload_json, captured_at_utc)
            VALUES ({Guid.NewGuid()}, {kind}, {sess}, {provider}, {q.ToString()}, CAST({json} AS jsonb), {cap.UtcDateTime});
            """, ct);
    }

    private async Task<T?> GetLatestSnapshotAsync<T>(string kind, CancellationToken ct) where T : class
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        var conn = db.Database.GetDbConnection();
        if (conn.State != System.Data.ConnectionState.Open) await conn.OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT payload_json::text FROM ume_market_snapshots WHERE kind = @k ORDER BY captured_at_utc DESC LIMIT 1";
        var p = cmd.CreateParameter(); p.ParameterName = "k"; p.Value = kind; cmd.Parameters.Add(p);
        var raw = await cmd.ExecuteScalarAsync(ct) as string;
        return raw is null ? null : JsonSerializer.Deserialize<T>(raw, JsonOpts);
    }

    public async Task<IReadOnlyList<WatchlistDto>> GetWatchlistsAsync(CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        var conn = db.Database.GetDbConnection();
        if (conn.State != System.Data.ConnectionState.Open) await conn.OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT w.watchlist_id, w.name, w.description, w.created_at_utc, w.updated_at_utc, COUNT(i.item_id)::int FROM ume_watchlists w LEFT JOIN ume_watchlist_items i ON i.watchlist_id = w.watchlist_id GROUP BY w.watchlist_id ORDER BY w.updated_at_utc DESC";
        var list = new List<WatchlistDto>();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            list.Add(new WatchlistDto(
                r.GetGuid(0), r.GetString(1), r.GetString(2),
                new DateTimeOffset(DateTime.SpecifyKind(r.GetDateTime(3), DateTimeKind.Utc)),
                new DateTimeOffset(DateTime.SpecifyKind(r.GetDateTime(4), DateTimeKind.Utc)),
                r.GetInt32(5)));
        }
        return list;
    }

    public async Task<WatchlistDto> CreateWatchlistAsync(string name, string description, CancellationToken ct = default)
    {
        var id = Guid.NewGuid();
        var now = new DateTimeOffset(_clock.UtcNow, TimeSpan.Zero);
        await using var db = await _factory.CreateDbContextAsync(ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO ume_watchlists (watchlist_id, name, description, created_at_utc, updated_at_utc)
            VALUES ({id}, {name}, {description}, {now.UtcDateTime}, {now.UtcDateTime});
            """, ct);
        return new WatchlistDto(id, name, description, now, now, 0);
    }

    public async Task<(WatchlistDto? Watchlist, IReadOnlyList<WatchlistItemDto> Items)> GetWatchlistDetailAsync(Guid watchlistId, CancellationToken ct = default)
    {
        var all = await GetWatchlistsAsync(ct);
        var wl = all.FirstOrDefault(w => w.WatchlistId == watchlistId);
        if (wl is null) return (null, []);
        var items = (await GetAllWatchlistItemsAsync(500, ct)).Where(i => i.WatchlistId == watchlistId).ToList();
        return (wl, items);
    }

    public async Task<WatchlistItemDto?> AddWatchlistItemAsync(Guid watchlistId, string symbol, string scannerId, string direction, decimal referencePrice, decimal? stopLoss, decimal? target1, decimal? score, string provider, CancellationToken ct = default)
    {
        var id = Guid.NewGuid();
        var now = new DateTimeOffset(_clock.UtcNow, TimeSpan.Zero);
        await using var db = await _factory.CreateDbContextAsync(ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO ume_watchlist_items (
                item_id, watchlist_id, symbol, scanner_id, direction, reference_price, current_price,
                stop_loss, target1, original_score, latest_score, stage, return_pct, provider,
                first_recommended_at_utc, last_updated_at_utc
            ) VALUES (
                {id}, {watchlistId}, {symbol.ToUpperInvariant()}, {scannerId}, {direction.ToUpperInvariant()},
                {referencePrice}, {referencePrice}, {stopLoss}, {target1}, {score}, {score}, 'Watch', 0,
                {provider}, {now.UtcDateTime}, {now.UtcDateTime}
            );
            UPDATE ume_watchlists SET updated_at_utc = {now.UtcDateTime} WHERE watchlist_id = {watchlistId};
            """, ct);
        return new WatchlistItemDto(id, watchlistId, symbol.ToUpperInvariant(), scannerId, direction.ToUpperInvariant(),
            referencePrice, referencePrice, stopLoss, target1, score, score, CandidateLifecycleStage.Watch,
            0m, null, 0m, 0m, null, provider, now, now);
    }

    public async Task<bool> DeleteWatchlistItemAsync(Guid watchlistId, Guid itemId, CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        var rows = await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM ume_watchlist_items WHERE watchlist_id = {watchlistId} AND item_id = {itemId};", ct);
        return rows > 0;
    }

    public async Task<IReadOnlyList<WatchlistItemDto>> GetAllWatchlistItemsAsync(int limit = 200, CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        var conn = db.Database.GetDbConnection();
        if (conn.State != System.Data.ConnectionState.Open) await conn.OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = $"SELECT item_id, watchlist_id, symbol, scanner_id, direction, reference_price, current_price, stop_loss, target1, original_score, latest_score, stage, return_pct, nifty_relative_return_pct, max_favourable_excursion_pct, max_adverse_excursion_pct, invalidation_reason, provider, first_recommended_at_utc, last_updated_at_utc FROM ume_watchlist_items ORDER BY last_updated_at_utc DESC LIMIT {Math.Clamp(limit, 1, 500)}";
        var list = new List<WatchlistItemDto>();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            Enum.TryParse<CandidateLifecycleStage>(r.GetString(11), true, out var stage);
            list.Add(new WatchlistItemDto(
                r.GetGuid(0), r.GetGuid(1), r.GetString(2), r.GetString(3), r.GetString(4),
                r.GetDecimal(5),
                r.IsDBNull(6) ? null : r.GetDecimal(6),
                r.IsDBNull(7) ? null : r.GetDecimal(7),
                r.IsDBNull(8) ? null : r.GetDecimal(8),
                r.IsDBNull(9) ? null : r.GetDecimal(9),
                r.IsDBNull(10) ? null : r.GetDecimal(10),
                stage,
                r.IsDBNull(12) ? null : r.GetDecimal(12),
                r.IsDBNull(13) ? null : r.GetDecimal(13),
                r.IsDBNull(14) ? null : r.GetDecimal(14),
                r.IsDBNull(15) ? null : r.GetDecimal(15),
                r.IsDBNull(16) ? null : r.GetString(16),
                r.GetString(17),
                new DateTimeOffset(DateTime.SpecifyKind(r.GetDateTime(18), DateTimeKind.Utc)),
                new DateTimeOffset(DateTime.SpecifyKind(r.GetDateTime(19), DateTimeKind.Utc))));
        }
        return list;
    }

    public async Task UpdateWatchlistItemPriceAsync(Guid itemId, decimal currentPrice, decimal? niftyReturnPct, CancellationToken ct = default)
    {
        var now = new DateTimeOffset(_clock.UtcNow, TimeSpan.Zero);
        await using var db = await _factory.CreateDbContextAsync(ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE ume_watchlist_items
            SET current_price = {currentPrice},
                return_pct = CASE WHEN reference_price > 0 THEN
                    ROUND(CASE WHEN direction LIKE 'SHORT%' THEN (reference_price - {currentPrice}) / reference_price * 100
                               ELSE ({currentPrice} - reference_price) / reference_price * 100 END, 2)
                    ELSE 0 END,
                nifty_relative_return_pct = CASE WHEN {niftyReturnPct} IS NOT NULL AND reference_price > 0 THEN
                    ROUND((CASE WHEN direction LIKE 'SHORT%' THEN (reference_price - {currentPrice}) / reference_price * 100
                                ELSE ({currentPrice} - reference_price) / reference_price * 100 END) - {niftyReturnPct}, 2)
                    ELSE nifty_relative_return_pct END,
                last_updated_at_utc = {now.UtcDateTime}
            WHERE item_id = {itemId};
            """, ct);
    }

    public async Task SaveBacktestRunAsync(BacktestRunSummary summary, CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        var json = JsonSerializer.Serialize(summary, JsonOpts);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO ume_backtest_runs (backtest_id, scanner_id, symbol, payload_json, executed_at_utc)
            VALUES ({summary.BacktestId}, {summary.ScannerId}, {summary.Symbol}, CAST({json} AS jsonb), {summary.ExecutedAtUtc.UtcDateTime});
            """, ct);
    }

    public async Task<IReadOnlyList<BacktestRunSummary>> GetBacktestRunsAsync(int limit = 30, CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        var conn = db.Database.GetDbConnection();
        if (conn.State != System.Data.ConnectionState.Open) await conn.OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = $"SELECT payload_json::text FROM ume_backtest_runs ORDER BY executed_at_utc DESC LIMIT {Math.Clamp(limit, 1, 100)}";
        var list = new List<BacktestRunSummary>();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            var x = JsonSerializer.Deserialize<BacktestRunSummary>(r.GetString(0), JsonOpts);
            if (x is not null) list.Add(x);
        }
        return list;
    }

    public async Task<IReadOnlyList<MarketBasketDto>> GetBasketsAsync(CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        var conn = db.Database.GetDbConnection();
        if (conn.State != System.Data.ConnectionState.Open) await conn.OpenAsync(ct);

        var itemsByBasket = new Dictionary<Guid, List<MarketBasketItemDto>>();
        await using (var itemCmd = conn.CreateCommand())
        {
            itemCmd.CommandText = "SELECT item_id, basket_id, symbol, security_id, exchange_segment, display_name, added_at_utc FROM ume_basket_items ORDER BY added_at_utc ASC";
            await using var ir = await itemCmd.ExecuteReaderAsync(ct);
            while (await ir.ReadAsync(ct))
            {
                var item = new MarketBasketItemDto(
                    ir.GetGuid(0), ir.GetGuid(1), ir.GetString(2), ir.GetString(3),
                    ir.GetString(4), ir.GetString(5), new DateTimeOffset(ir.GetDateTime(6), TimeSpan.Zero));
                if (!itemsByBasket.TryGetValue(item.BasketId, out var lst))
                {
                    lst = [];
                    itemsByBasket[item.BasketId] = lst;
                }
                lst.Add(item);
            }
        }

        var baskets = new List<MarketBasketDto>();
        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT basket_id, name, description, created_at_utc, updated_at_utc FROM ume_baskets ORDER BY updated_at_utc DESC, name ASC";
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                var id = r.GetGuid(0);
                baskets.Add(new MarketBasketDto(
                    id, r.GetString(1), r.GetString(2),
                    new DateTimeOffset(r.GetDateTime(3), TimeSpan.Zero),
                    new DateTimeOffset(r.GetDateTime(4), TimeSpan.Zero),
                    itemsByBasket.TryGetValue(id, out var items) ? items : []));
            }
        }

        return baskets;
    }

    public async Task<MarketBasketDto?> GetBasketByIdAsync(Guid basketId, CancellationToken ct = default)
    {
        var all = await GetBasketsAsync(ct);
        return all.FirstOrDefault(b => b.BasketId == basketId);
    }

    public async Task<MarketBasketDto> CreateBasketAsync(string name, string description, CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        var id = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        var cleanName = string.IsNullOrWhiteSpace(name) ? "My Basket" : name.Trim();
        var cleanDesc = description?.Trim() ?? string.Empty;
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO ume_baskets (basket_id, name, description, created_at_utc, updated_at_utc)
            VALUES ({id}, {cleanName}, {cleanDesc}, {now.UtcDateTime}, {now.UtcDateTime});
            """, ct);
        return new MarketBasketDto(id, cleanName, cleanDesc, now, now, []);
    }

    public async Task<MarketBasketDto?> UpdateBasketAsync(Guid basketId, string name, string description, CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        var now = DateTimeOffset.UtcNow;
        var cleanName = string.IsNullOrWhiteSpace(name) ? "My Basket" : name.Trim();
        var cleanDesc = description?.Trim() ?? string.Empty;
        var rows = await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE ume_baskets
            SET name = {cleanName}, description = {cleanDesc}, updated_at_utc = {now.UtcDateTime}
            WHERE basket_id = {basketId};
            """, ct);
        if (rows == 0) return null;
        return await GetBasketByIdAsync(basketId, ct);
    }

    public async Task<bool> DeleteBasketAsync(Guid basketId, CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        var rows = await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM ume_baskets WHERE basket_id = {basketId};", ct);
        return rows > 0;
    }

    public async Task<MarketBasketItemDto?> AddBasketItemAsync(
        Guid basketId,
        string symbol,
        string securityId,
        string exchangeSegment,
        string displayName,
        CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        var cleanSymbol = symbol.Trim().ToUpperInvariant();
        if (string.IsNullOrWhiteSpace(cleanSymbol)) return null;

        var now = DateTimeOffset.UtcNow;
        var itemId = Guid.NewGuid();
        var cleanSecId = string.IsNullOrWhiteSpace(securityId) ? cleanSymbol : securityId.Trim();
        var cleanSeg = string.IsNullOrWhiteSpace(exchangeSegment) ? "NSE_EQ" : exchangeSegment.Trim();
        var cleanDisplay = string.IsNullOrWhiteSpace(displayName) ? cleanSymbol : displayName.Trim();

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO ume_basket_items (item_id, basket_id, symbol, security_id, exchange_segment, display_name, added_at_utc)
            VALUES ({itemId}, {basketId}, {cleanSymbol}, {cleanSecId}, {cleanSeg}, {cleanDisplay}, {now.UtcDateTime})
            ON CONFLICT (basket_id, symbol) DO UPDATE
            SET security_id = EXCLUDED.security_id,
                exchange_segment = EXCLUDED.exchange_segment,
                display_name = EXCLUDED.display_name;
            UPDATE ume_baskets SET updated_at_utc = {now.UtcDateTime} WHERE basket_id = {basketId};
            """, ct);

        return new MarketBasketItemDto(itemId, basketId, cleanSymbol, cleanSecId, cleanSeg, cleanDisplay, now);
    }

    public async Task<bool> DeleteBasketItemAsync(Guid basketId, Guid itemId, CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        var now = DateTimeOffset.UtcNow;
        var rows = await db.Database.ExecuteSqlInterpolatedAsync($"""
            DELETE FROM ume_basket_items WHERE basket_id = {basketId} AND item_id = {itemId};
            UPDATE ume_baskets SET updated_at_utc = {now.UtcDateTime} WHERE basket_id = {basketId};
            """, ct);
        return rows > 0;
    }
}
