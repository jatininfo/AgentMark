using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.SemanticKernel;
using Microsoft.SemanticKernel.ChatCompletion;
using Microsoft.SemanticKernel.Connectors.OpenAI;
using TradingAgent.Agent.Plugins;
using TradingAgent.Domain.Configuration;
using TradingAgent.Domain.Interfaces;
using TradingAgent.Domain.Models;

namespace TradingAgent.Agent;

/// <summary>
/// Event-driven AI enrichment layer using Microsoft Semantic Kernel.
/// Invoked ONLY after deterministic strategy + DynamicStrikeSelector produce a valid setup.
/// Enforces a hard 5-second timeout with deterministic fallback.
/// </summary>
public sealed class SemanticKernelEnrichmentAgent : IAiEnrichmentAgent
{
    private const string FallbackMessage = "AI Context unavailable (timeout) — Deterministic signal valid";

    private readonly AiOptions _options;
    private readonly IPortfolioContextProvider _portfolioProvider;
    private readonly IMarketContextProvider _marketContextProvider;
    private readonly INewsContextProvider _newsProvider;
    private readonly ILogger<SemanticKernelEnrichmentAgent> _logger;
    private readonly object _kernelLock = new();
    private string _cachedKernelSignature = string.Empty;
    private Kernel? _cachedKernel;

    public SemanticKernelEnrichmentAgent(
        IOptions<AiOptions> options,
        IPortfolioContextProvider portfolioProvider,
        IMarketContextProvider marketContextProvider,
        INewsContextProvider newsProvider,
        ILogger<SemanticKernelEnrichmentAgent> logger)
    {
        _options = options.Value;
        _portfolioProvider = portfolioProvider;
        _marketContextProvider = marketContextProvider;
        _newsProvider = newsProvider;
        _logger = logger;
    }

    private Kernel? GetOrCreateKernel()
    {
        if (!_options.Enabled || string.IsNullOrWhiteSpace(_options.ApiKey))
        {
            return null;
        }

        var sig = $"{_options.Provider}|{_options.ModelId}|{_options.Endpoint}|{_options.ApiKey}";
        lock (_kernelLock)
        {
            if (_cachedKernel is not null && string.Equals(_cachedKernelSignature, sig, StringComparison.Ordinal))
            {
                return _cachedKernel;
            }
            _cachedKernel = BuildKernel();
            _cachedKernelSignature = sig;
            return _cachedKernel;
        }
    }

    public async Task<AiEnrichmentResult> EnrichAsync(SignalEvent signal, SelectedContract contract, CancellationToken ct = default)
    {
        var kernel = GetOrCreateKernel();
        if (kernel is null)
        {
            return BuildDeterministicFallback(signal, contract, "AI enrichment disabled or API key not configured");
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(Math.Max(1, _options.TimeoutSeconds)));

        try
        {
            var chat = kernel.GetRequiredService<IChatCompletionService>();
            var history = new ChatHistory();
            history.AddSystemMessage("""
                You are a quantitative NSE options risk analyst reviewing a deterministic trade setup.
                Use the provided read-only tools to check portfolio margin, daily P&L, VIX regime, and news.
                Never alter prices, strikes, or lot sizes.
                Respond strictly as raw JSON matching this schema:
                {
                  "approvedForNotification": true,
                  "confidenceScore": 1-10 integer,
                  "summaryRationale": ["concise bullet 1", "concise bullet 2", "concise bullet 3"]
                }
                """);

            history.AddUserMessage(JsonSerializer.Serialize(new
            {
                signal.Underlying,
                Direction = signal.Direction.ToString(),
                signal.FuturesPrice,
                signal.SessionVwap,
                signal.Rvol,
                signal.SqueezeBarsCount,
                signal.IndiaVix,
                signal.Vix5DaySlope,
                signal.OiCatalystReason,
                Contract = new
                {
                    contract.TradingSymbol,
                    contract.Regime,
                    contract.Ltp,
                    contract.Delta,
                    contract.Gamma,
                    contract.Theta,
                    contract.Vega,
                    contract.RecommendedLots,
                    contract.HardSlPct,
                    contract.TimeStopMinutes
                }
            }));

            var executionSettings = new OpenAIPromptExecutionSettings
            {
                Temperature = 0.1,
                MaxTokens = 300,
                FunctionChoiceBehavior = FunctionChoiceBehavior.Auto()
            };

            var response = await chat.GetChatMessageContentAsync(history, executionSettings, kernel, timeoutCts.Token);
            var parsed = ParseStructuredResponse(response.Content);
            if (parsed is not null)
            {
                return parsed;
            }

            return BuildDeterministicFallback(signal, contract, "Malformed AI JSON response");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            _logger.LogWarning("Semantic Kernel enrichment timed out after {TimeoutSeconds}s; using deterministic fallback", _options.TimeoutSeconds);
            return new AiEnrichmentResult(
                true,
                7,
                [
                    FallbackMessage,
                    $"{signal.SqueezeBarsCount}-bar Squeeze breakout on {signal.Rvol:0.0}x RVOL",
                    signal.OiCatalystReason
                ],
                UsedFallback: true,
                FallbackReason: "Timeout");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Semantic Kernel enrichment failed; falling back deterministically");
            return BuildDeterministicFallback(signal, contract, ex.Message);
        }
    }

    public static AiEnrichmentResult? ParseStructuredResponse(string? content)
    {
        if (string.IsNullOrWhiteSpace(content)) return null;

        var json = content.Trim();
        if (json.StartsWith("```"))
        {
            var firstNewline = json.IndexOf('\n');
            var lastFence = json.LastIndexOf("```", StringComparison.Ordinal);
            if (firstNewline > 0 && lastFence > firstNewline)
            {
                json = json[(firstNewline + 1)..lastFence].Trim();
            }
        }

        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var approved = !root.TryGetProperty("approvedForNotification", out var a) || a.GetBoolean();
            var score = root.TryGetProperty("confidenceScore", out var s) ? Math.Clamp(s.GetInt32(), 1, 10) : 7;
            var bullets = new List<string>(3);
            if (root.TryGetProperty("summaryRationale", out var r) && r.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in r.EnumerateArray().Take(3))
                {
                    var text = item.GetString();
                    if (!string.IsNullOrWhiteSpace(text)) bullets.Add(text);
                }
            }

            if (bullets.Count == 0) return null;
            return new AiEnrichmentResult(approved, score, bullets, UsedFallback: false);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private AiEnrichmentResult BuildDeterministicFallback(SignalEvent signal, SelectedContract contract, string reason) =>
        new(
            ApprovedForNotification: true,
            ConfidenceScore: 7,
            SummaryRationale:
            [
                $"{signal.SqueezeBarsCount}-bar TTM Squeeze breakout on {signal.Rvol:0.0}x RVOL vs VWAP ₹{signal.SessionVwap:0.00}",
                signal.OiCatalystReason,
                $"VIX 5D slope {signal.Vix5DaySlope:+0.00;-0.00;0.00}: {contract.Regime} selected (Δ {contract.Delta:0.00})"
            ],
            UsedFallback: true,
            FallbackReason: reason);

    private Kernel BuildKernel()
    {
        var builder = Kernel.CreateBuilder();

        if (!string.IsNullOrWhiteSpace(_options.Endpoint) && _options.Provider.Equals("AzureOpenAI", StringComparison.OrdinalIgnoreCase))
        {
            builder.AddAzureOpenAIChatCompletion(_options.ModelId, _options.Endpoint, _options.ApiKey);
        }
        else if (!string.IsNullOrWhiteSpace(_options.Endpoint))
        {
            // Supports OpenAI-compatible gateways including Gemini's OpenAI compatibility endpoint.
#pragma warning disable SKEXP0010
            builder.AddOpenAIChatCompletion(_options.ModelId, new Uri(_options.Endpoint), _options.ApiKey);
#pragma warning restore SKEXP0010
        }
        else
        {
            builder.AddOpenAIChatCompletion(_options.ModelId, _options.ApiKey);
        }

        builder.Plugins.AddFromObject(new DhanPortfolioPlugin(_portfolioProvider), "DhanPortfolio");
        builder.Plugins.AddFromObject(new MarketContextPlugin(_marketContextProvider), "MarketContext");
        builder.Plugins.AddFromObject(new NewsPlugin(_newsProvider), "News");

        return builder.Build();
    }
}
