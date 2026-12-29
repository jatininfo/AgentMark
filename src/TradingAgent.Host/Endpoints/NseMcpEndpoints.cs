using TradingAgent.Domain.Time;
using TradingAgent.Domain.Universal;
using TradingAgent.Host.Services;

namespace TradingAgent.Host.Endpoints;

public sealed record NseMcpToolCallRequest(string Server, string ToolName, Dictionary<string, object?>? Arguments = null);

public static class NseMcpEndpoints
{
    public static WebApplication MapNseMcpEndpoints(this WebApplication app)
    {
        var read = app.MapGroup("/api/v1/nse-mcp").AddEndpointFilter(DashboardAuth.RequireAuth(writeOnly: false));
        var write = app.MapGroup("/api/v1/nse-mcp").AddEndpointFilter(DashboardAuth.RequireAuth(writeOnly: true));

        read.MapGet("/status", async (INseMcpClient client, IClock clock, CancellationToken ct) =>
        {
            var report = await client.CheckHealthAsync(ct);
            return Results.Ok(new
            {
                report.Enabled,
                report.Healthy,
                report.Bhavcopy,
                report.MarketLive,
                disclaimer = "Official NSE MCP servers (mcp.nseindia.in): free informational data; CM Live is delayed 1-3 min and EOD bhavcopy prices are unadjusted for splits/bonuses. DhanHQ remains primary for live V-Squeeze execution.",
                generatedAtUtc = clock.UtcNow
            });
        });

        read.MapGet("/tools", async (string? server, INseMcpClient client, IClock clock, CancellationToken ct) =>
        {
            var tools = await client.ListToolsAsync(server ?? "all", ct);
            return Results.Ok(new
            {
                count = tools.Count,
                tools,
                generatedAtUtc = clock.UtcNow
            });
        });

        read.MapGet("/bhavcopy/history/{symbol}", async (
            string symbol,
            int? days,
            string? endDate,
            INseMcpClient client,
            IClock clock,
            CancellationToken ct) =>
        {
            DateOnly? parsedEnd = DateOnly.TryParse(endDate, out var d) ? d : null;
            var candles = await client.GetStockHistoryAsync(symbol, days ?? 90, parsedEnd, ct);
            return Results.Ok(new
            {
                symbol = symbol.Trim().ToUpperInvariant(),
                days = days ?? 90,
                count = candles.Count,
                provider = "NSE_MCP_BHAVCOPY",
                unadjustedWarning = "Daily bhavcopy prices are unadjusted for splits/bonuses. Cross-check corporate actions before computing long-range returns.",
                candles,
                generatedAtUtc = clock.UtcNow
            });
        });

        read.MapGet("/bhavcopy/breadth", async (
            string? date,
            bool? save,
            INseMcpClient client,
            IUniversalRepository repo,
            IProviderRegistry registry,
            IClock clock,
            CancellationToken ct) =>
        {
            DateOnly? parsedDate = DateOnly.TryParse(date, out var d) ? d : null;
            var breadth = await client.GetMarketBreadthAsync(parsedDate, ct);
            if (breadth is not null)
            {
                registry.RecordSuccess("NSE_MCP_BHAVCOPY");
                if (save == true)
                {
                    await repo.SaveBreadthSnapshotAsync(breadth, ct);
                }
            }
            return Results.Ok(new
            {
                available = breadth is not null,
                saved = save == true && breadth is not null,
                breadth,
                generatedAtUtc = clock.UtcNow
            });
        });

        read.MapGet("/bhavcopy/mood", async (string? date, INseMcpClient client, IClock clock, CancellationToken ct) =>
        {
            DateOnly? parsedDate = DateOnly.TryParse(date, out var d) ? d : null;
            var mood = await client.GetMarketMoodAsync(parsedDate, ct);
            return Results.Ok(new
            {
                available = mood is not null,
                mood,
                generatedAtUtc = clock.UtcNow
            });
        });

        read.MapGet("/bhavcopy/52w/{symbol}", async (string symbol, INseMcpClient client, IClock clock, CancellationToken ct) =>
        {
            var res = await client.Get52WeekHighLowAsync(symbol, ct);
            return Results.Ok(new { symbol = symbol.Trim().ToUpperInvariant(), result = res, generatedAtUtc = clock.UtcNow });
        });

        read.MapGet("/bhavcopy/corporate-actions/{symbol}", async (string symbol, INseMcpClient client, IClock clock, CancellationToken ct) =>
        {
            var res = await client.GetCorporateActionsAsync(symbol, ct);
            return Results.Ok(new { symbol = symbol.Trim().ToUpperInvariant(), result = res, generatedAtUtc = clock.UtcNow });
        });

        read.MapGet("/bhavcopy/indices", async (string? date, INseMcpClient client, IClock clock, CancellationToken ct) =>
        {
            DateOnly? parsedDate = DateOnly.TryParse(date, out var d) ? d : null;
            var res = await client.GetIndexSnapshotAsync(parsedDate, ct);
            return Results.Ok(new { result = res, generatedAtUtc = clock.UtcNow });
        });

        read.MapGet("/live/quote/{symbol}", async (string symbol, INseMcpClient client, IClock clock, CancellationToken ct) =>
        {
            var quote = await client.GetEquityQuoteAsync(symbol, ct);
            return Results.Ok(new
            {
                found = quote is not null,
                quote,
                note = "NSE CM Market Live MCP quotes are 1-3 min delayed during market hours.",
                generatedAtUtc = clock.UtcNow
            });
        });

        read.MapGet("/live/movers", async (string? source, int? limit, string? date, INseMcpClient client, IClock clock, CancellationToken ct) =>
        {
            DateOnly? parsedDate = DateOnly.TryParse(date, out var d) ? d : null;
            var res = await client.GetTopMoversAsync(source ?? "live", limit ?? 10, parsedDate, ct);
            return Results.Ok(new
            {
                res.Source,
                res.Gainers,
                res.Losers,
                res.Error,
                generatedAtUtc = clock.UtcNow
            });
        });

        write.MapPost("/tools/call", async (NseMcpToolCallRequest body, INseMcpClient client, IClock clock, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(body.ToolName))
            {
                return Results.BadRequest(new { error = "toolName is required." });
            }
            var res = await client.CallToolAsync(body.Server ?? "bhavcopy", body.ToolName, body.Arguments, ct);
            return Results.Ok(new { result = res, generatedAtUtc = clock.UtcNow });
        });

        return app;
    }
}
