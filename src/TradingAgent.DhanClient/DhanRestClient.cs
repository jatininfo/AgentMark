using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TradingAgent.Domain.Configuration;
using TradingAgent.Domain.Enums;
using TradingAgent.Domain.Interfaces;
using TradingAgent.Domain.Models;
using TradingAgent.Domain.Time;

namespace TradingAgent.DhanClient;

public sealed class DhanRestClient : IDhanRestClient
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private readonly HttpClient _readClient;
    private readonly HttpClient _orderClient;
    private readonly DhanRateLimiters _rateLimiters;
    private readonly DhanOptions _options;
    private readonly IClock _clock;
    private readonly ILogger<DhanRestClient> _logger;

    public DhanRestClient(
        HttpClient readClient,
        HttpClient orderClient,
        DhanRateLimiters rateLimiters,
        IOptions<DhanOptions> options,
        IClock clock,
        ILogger<DhanRestClient> logger)
    {
        _readClient = readClient;
        _orderClient = orderClient;
        _rateLimiters = rateLimiters;
        _options = options.Value;
        _clock = clock;
        _logger = logger;
    }

    public async Task<bool> CheckProfileHealthAsync(CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(_options.AccessToken))
        {
            _logger.LogWarning("Dhan AccessToken is not configured; profile health check skipped.");
            return false;
        }

        using var lease = await _rateLimiters.DataLimiter.AcquireAsync(1, ct);
        if (!lease.IsAcquired) return false;

        try
        {
            using var req = CreateRequest(HttpMethod.Get, "/profile");
            using var resp = await _readClient.SendAsync(req, ct);
            if (!resp.IsSuccessStatusCode)
            {
                var errBody = await ReadErrorBodySafeAsync(resp, ct);
                _logger.LogError("Dhan profile check failed with HTTP {Status}: {Body}", (int)resp.StatusCode, errBody);
                return false;
            }
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Dhan profile health check threw exception");
            return false;
        }
    }

    public async Task<FundLimitSnapshot> GetFundLimitAsync(CancellationToken ct = default)
    {
        using var lease = await _rateLimiters.DataLimiter.AcquireAsync(1, ct);
        if (!lease.IsAcquired) throw new InvalidOperationException("Dhan data rate limit exceeded for fundlimit.");

        using var req = CreateRequest(HttpMethod.Get, "/fundlimit");
        using var resp = await _readClient.SendAsync(req, ct);
        await EnsureDhanSuccessAsync(resp, "GET /fundlimit", ct);

        using var doc = await JsonDocument.ParseAsync(await resp.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
        var root = doc.RootElement;
        return new FundLimitSnapshot(
            GetDecimal(root, "availabelBalance", "availableBalance"),
            GetDecimal(root, "utilizedAmount"),
            GetDecimal(root, "collateralAmount"),
            GetDecimal(root, "withdrawableBalance"),
            _clock.UtcNow);
    }

    public async Task<IReadOnlyList<BrokerPosition>> GetPositionsAsync(CancellationToken ct = default)
    {
        using var lease = await _rateLimiters.DataLimiter.AcquireAsync(1, ct);
        if (!lease.IsAcquired) throw new InvalidOperationException("Dhan data rate limit exceeded for positions.");

        using var req = CreateRequest(HttpMethod.Get, "/positions");
        using var resp = await _readClient.SendAsync(req, ct);
        await EnsureDhanSuccessAsync(resp, "GET /positions", ct);

        using var doc = await JsonDocument.ParseAsync(await resp.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
        if (doc.RootElement.ValueKind != JsonValueKind.Array) return [];

        var results = new List<BrokerPosition>();
        foreach (var el in doc.RootElement.EnumerateArray())
        {
            results.Add(new BrokerPosition(
                GetString(el, "securityId"),
                GetString(el, "tradingSymbol"),
                GetString(el, "exchangeSegment"),
                (int)GetLong(el, "netQty"),
                GetDecimal(el, "buyAvg"),
                GetDecimal(el, "sellAvg"),
                GetDecimal(el, "realizedProfit"),
                GetDecimal(el, "unrealizedProfit")));
        }
        return results;
    }

    public async Task<IReadOnlyList<DateOnly>> GetOptionExpiryListAsync(int underlyingScrip, string underlyingSeg, CancellationToken ct = default)
    {
        using var lease = await _rateLimiters.OptionChainLimiter.AcquireAsync(1, ct);
        if (!lease.IsAcquired) throw new InvalidOperationException("Dhan option chain rate limit exceeded for expirylist.");

        using var req = CreateRequest(HttpMethod.Post, "/optionchain/expirylist", new
        {
            UnderlyingScrip = underlyingScrip,
            UnderlyingSeg = underlyingSeg
        });

        using var resp = await _readClient.SendAsync(req, ct);
        await EnsureDhanSuccessAsync(resp, "POST /optionchain/expirylist", ct);

        using var doc = await JsonDocument.ParseAsync(await resp.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
        if (!doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var expiries = new List<DateOnly>();
        foreach (var item in data.EnumerateArray())
        {
            var raw = item.GetString();
            if (DateOnly.TryParseExact(raw, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            {
                expiries.Add(date);
            }
        }
        return expiries;
    }

    public async Task<OptionChainSnapshot> GetOptionChainAsync(
        int underlyingScrip,
        string underlyingSeg,
        DateOnly expiryDate,
        string underlyingSymbol,
        CancellationToken ct = default)
    {
        using var lease = await _rateLimiters.OptionChainLimiter.AcquireAsync(1, ct);
        if (!lease.IsAcquired) throw new InvalidOperationException("Dhan option chain rate limit exceeded.");

        using var req = CreateRequest(HttpMethod.Post, "/optionchain", new
        {
            UnderlyingScrip = underlyingScrip,
            UnderlyingSeg = underlyingSeg,
            Expiry = expiryDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
        });

        using var resp = await _readClient.SendAsync(req, ct);
        await EnsureDhanSuccessAsync(resp, "POST /optionchain", ct);

        using var doc = await JsonDocument.ParseAsync(await resp.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
        return ParseOptionChainJson(doc.RootElement, underlyingSymbol, underlyingScrip.ToString(CultureInfo.InvariantCulture), underlyingSeg, expiryDate, _clock.UtcNow);
    }

    public static OptionChainSnapshot ParseOptionChainJson(
        JsonElement root,
        string underlyingSymbol,
        string underlyingSecurityId,
        string underlyingSegment,
        DateOnly expiryDate,
        DateTime capturedAtUtc)
    {
        var data = root.TryGetProperty("data", out var d) ? d : root;
        var lastPrice = GetDecimal(data, "last_price");
        var strikes = new List<OptionStrikeData>();

        if (data.TryGetProperty("oc", out var oc) && oc.ValueKind == JsonValueKind.Object)
        {
            foreach (var strikeProp in oc.EnumerateObject())
            {
                if (!decimal.TryParse(strikeProp.Name, NumberStyles.Any, CultureInfo.InvariantCulture, out var strikePrice))
                {
                    continue;
                }

                if (strikeProp.Value.TryGetProperty("ce", out var ce) && ce.ValueKind == JsonValueKind.Object)
                {
                    strikes.Add(ParseStrikeLeg(ce, strikePrice, OptionType.Call));
                }

                if (strikeProp.Value.TryGetProperty("pe", out var pe) && pe.ValueKind == JsonValueKind.Object)
                {
                    strikes.Add(ParseStrikeLeg(pe, strikePrice, OptionType.Put));
                }
            }
        }

        return new OptionChainSnapshot(
            underlyingSymbol,
            underlyingSecurityId,
            underlyingSegment,
            expiryDate,
            lastPrice,
            capturedAtUtc,
            strikes);
    }

    public static object BuildIntradayChartPayload(
        string securityId,
        string exchangeSegment,
        string instrument,
        int intervalMinutes,
        DateTime fromUtc,
        DateTime toUtc)
    {
        var fromDate = IstTime.TodayIst(fromUtc).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        // DhanHQ v2 treats toDate as non-inclusive for date ranges; add 1 day so the current session is included.
        var toDateIst = IstTime.TodayIst(toUtc);
        var fromDateIst = IstTime.TodayIst(fromUtc);
        var inclusiveEnd = toDateIst <= fromDateIst ? fromDateIst.AddDays(1) : toDateIst.AddDays(1);
        var toDate = inclusiveEnd.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        return new
        {
            securityId,
            exchangeSegment,
            instrument,
            interval = intervalMinutes.ToString(CultureInfo.InvariantCulture),
            oi = "false",
            fromDate,
            toDate
        };
    }

    public async Task<IReadOnlyList<Candle>> GetIntradayHistoricalAsync(
        string securityId,
        string exchangeSegment,
        string instrument,
        int intervalMinutes,
        DateTime fromUtc,
        DateTime toUtc,
        CancellationToken ct = default)
    {
        using var lease = await _rateLimiters.DataLimiter.AcquireAsync(1, ct);
        if (!lease.IsAcquired) throw new InvalidOperationException("Dhan data rate limit exceeded for intraday charts.");

        var payload = BuildIntradayChartPayload(securityId, exchangeSegment, instrument, intervalMinutes, fromUtc, toUtc);
        using var req = CreateRequest(HttpMethod.Post, "/charts/intraday", payload);

        using var resp = await _readClient.SendAsync(req, ct);
        await EnsureDhanSuccessAsync(resp, "POST /charts/intraday", ct);

        using var doc = await JsonDocument.ParseAsync(await resp.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
        var tf = intervalMinutes == 1 ? CandleTimeframe.OneMinute : CandleTimeframe.FiveMinutes;
        return ParseChartArrays(doc.RootElement, securityId, tf);
    }

    public async Task<IReadOnlyList<Candle>> GetDailyHistoricalAsync(
        string securityId,
        string exchangeSegment,
        string instrument,
        DateOnly fromDate,
        DateOnly toDate,
        int expiryCode = 0,
        CancellationToken ct = default)
    {
        using var lease = await _rateLimiters.DataLimiter.AcquireAsync(1, ct);
        if (!lease.IsAcquired) throw new InvalidOperationException("Dhan data rate limit exceeded for daily charts.");

        using var req = CreateRequest(HttpMethod.Post, "/charts/historical", new
        {
            securityId,
            exchangeSegment,
            instrument,
            expiryCode,
            oi = "false",
            fromDate = fromDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            toDate = toDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
        });

        using var resp = await _readClient.SendAsync(req, ct);
        await EnsureDhanSuccessAsync(resp, "POST /charts/historical", ct);

        using var doc = await JsonDocument.ParseAsync(await resp.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
        return ParseChartArrays(doc.RootElement, securityId, CandleTimeframe.Daily);
    }

    public async Task<IReadOnlyList<Candle>> GetRollingOptionHistoricalAsync(
        string securityId,
        string exchangeSegment,
        string instrument,
        int intervalMinutes,
        string expiryFlag,
        int expiryCode,
        string strike,
        OptionType optionType,
        DateOnly fromDate,
        DateOnly toDate,
        CancellationToken ct = default)
    {
        using var lease = await _rateLimiters.DataLimiter.AcquireAsync(1, ct);
        if (!lease.IsAcquired) throw new InvalidOperationException("Dhan data rate limit exceeded for rolling option charts.");

        using var req = CreateRequest(HttpMethod.Post, "/charts/rollingoption", new
        {
            exchangeSegment,
            interval = intervalMinutes.ToString(CultureInfo.InvariantCulture),
            securityId,
            instrument,
            expiryFlag,
            expiryCode = expiryCode.ToString(CultureInfo.InvariantCulture),
            strike,
            drvOptionType = optionType == OptionType.Call ? "CALL" : "PUT",
            requiredData = new[] { "open", "high", "low", "close", "iv", "volume", "oi", "spot", "strike" },
            fromDate = fromDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            toDate = toDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
        });

        using var resp = await _readClient.SendAsync(req, ct);
        await EnsureDhanSuccessAsync(resp, "POST /charts/rollingoption", ct);

        using var doc = await JsonDocument.ParseAsync(await resp.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
        var legKey = optionType == OptionType.Call ? "ce" : "pe";
        if (!doc.RootElement.TryGetProperty("data", out var data)
            || !data.TryGetProperty(legKey, out var leg)
            || leg.ValueKind != JsonValueKind.Object)
        {
            return [];
        }

        var tf = intervalMinutes == 1 ? CandleTimeframe.OneMinute : CandleTimeframe.FiveMinutes;
        return ParseChartArrays(leg, $"{securityId}_{strike}_{optionType}", tf);
    }

    /// <summary>
    /// Places an order via POST /v2/orders using a non-retrying HttpClient.
    /// On timeout or ambiguous transport error, returns RequiresReconciliation=true instead of retrying.
    /// </summary>
    public async Task<OrderResult> PlaceOrderAsync(OrderRequest request, CancellationToken ct = default)
    {
        using var lease = await _rateLimiters.OrderLimiter.AcquireAsync(1, ct);
        if (!lease.IsAcquired)
        {
            return new OrderResult(false, request.CorrelationId, null, BrokerOrderStatus.Rejected, null, 0, "Order rate limit exceeded");
        }

        var payload = new
        {
            dhanClientId = _options.ClientId,
            correlationId = request.CorrelationId,
            transactionType = request.Side == OrderSide.Buy ? "BUY" : "SELL",
            exchangeSegment = request.ExchangeSegment.ToApiString(),
            productType = request.ProductType,
            orderType = MapOrderType(request.OrderType),
            validity = request.Validity,
            securityId = request.SecurityId,
            quantity = request.Quantity,
            disclosedQuantity = 0,
            price = request.OrderType is OrderType.Market or OrderType.StopLossMarket ? 0m : request.Price,
            triggerPrice = request.OrderType is OrderType.StopLoss or OrderType.StopLossMarket ? request.TriggerPrice : 0m,
            afterMarketOrder = false
        };

        try
        {
            using var req = CreateRequest(HttpMethod.Post, "/orders", payload);
            using var resp = await _orderClient.SendAsync(req, ct);
            var body = await resp.Content.ReadAsStringAsync(ct);

            if (!resp.IsSuccessStatusCode)
            {
                _logger.LogError("Dhan PlaceOrder failed HTTP {Status}: {Body}", (int)resp.StatusCode, body);
                return new OrderResult(false, request.CorrelationId, null, BrokerOrderStatus.Rejected, null, 0, body);
            }

            using var doc = JsonDocument.Parse(body);
            var orderId = GetString(doc.RootElement, "orderId");
            var status = ParseOrderStatus(GetString(doc.RootElement, "orderStatus"));
            return new OrderResult(true, request.CorrelationId, orderId, status, null, 0);
        }
        catch (Exception ex) when (ex is TaskCanceledException or HttpRequestException)
        {
            _logger.LogWarning(ex, "Dhan PlaceOrder ambiguous failure for correlationId={CorrelationId}; requires reconciliation (NO BLIND RETRY)", request.CorrelationId);
            return new OrderResult(false, request.CorrelationId, null, BrokerOrderStatus.Unknown, null, 0, ex.Message, RequiresReconciliation: true);
        }
    }

    public async Task<OrderResult> ModifyOrderAsync(
        string brokerOrderId,
        OrderType orderType,
        int quantity,
        decimal price,
        decimal triggerPrice,
        string validity = "DAY",
        CancellationToken ct = default)
    {
        using var lease = await _rateLimiters.OrderLimiter.AcquireAsync(1, ct);
        if (!lease.IsAcquired)
        {
            return new OrderResult(false, brokerOrderId, brokerOrderId, BrokerOrderStatus.Unknown, null, 0, "Order rate limit exceeded");
        }

        var payload = new
        {
            dhanClientId = _options.ClientId,
            orderId = brokerOrderId,
            orderType = MapOrderType(orderType),
            legName = string.Empty,
            quantity,
            price = orderType is OrderType.Market or OrderType.StopLossMarket ? 0m : price,
            disclosedQuantity = 0,
            triggerPrice = orderType is OrderType.StopLoss or OrderType.StopLossMarket ? triggerPrice : 0m,
            validity
        };

        using var req = CreateRequest(HttpMethod.Put, $"/orders/{Uri.EscapeDataString(brokerOrderId)}", payload);
        using var resp = await _orderClient.SendAsync(req, ct);
        var body = await resp.Content.ReadAsStringAsync(ct);

        if (!resp.IsSuccessStatusCode)
        {
            _logger.LogError("Dhan ModifyOrder failed HTTP {Status} for {OrderId}: {Body}", (int)resp.StatusCode, brokerOrderId, body);
            return new OrderResult(false, brokerOrderId, brokerOrderId, BrokerOrderStatus.Rejected, null, 0, body);
        }

        using var doc = JsonDocument.Parse(body);
        var status = ParseOrderStatus(GetString(doc.RootElement, "orderStatus"));
        return new OrderResult(true, brokerOrderId, brokerOrderId, status, null, 0);
    }

    public async Task<bool> CancelOrderAsync(string brokerOrderId, CancellationToken ct = default)
    {
        using var lease = await _rateLimiters.OrderLimiter.AcquireAsync(1, ct);
        if (!lease.IsAcquired) return false;

        using var req = CreateRequest(HttpMethod.Delete, $"/orders/{Uri.EscapeDataString(brokerOrderId)}");
        using var resp = await _orderClient.SendAsync(req, ct);
        if (!resp.IsSuccessStatusCode)
        {
            var errBody = await ReadErrorBodySafeAsync(resp, ct);
            _logger.LogWarning("Dhan CancelOrder returned HTTP {Status} for {OrderId}: {Body}", (int)resp.StatusCode, brokerOrderId, errBody);
            return false;
        }
        return true;
    }

    public async Task<OrderResult?> GetOrderByCorrelationIdAsync(string correlationId, CancellationToken ct = default)
    {
        using var lease = await _rateLimiters.DataLimiter.AcquireAsync(1, ct);
        if (!lease.IsAcquired) return null;

        using var req = CreateRequest(HttpMethod.Get, $"/orders/external/{Uri.EscapeDataString(correlationId)}");
        using var resp = await _readClient.SendAsync(req, ct);
        if (resp.StatusCode == HttpStatusCode.NotFound) return null;
        if (!resp.IsSuccessStatusCode)
        {
            var errBody = await ReadErrorBodySafeAsync(resp, ct);
            _logger.LogWarning("Dhan GetOrderByCorrelationId failed HTTP {Status} for {CorrelationId}: {Body}",
                (int)resp.StatusCode, correlationId, errBody);
            return null;
        }

        using var doc = await JsonDocument.ParseAsync(await resp.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
        var root = doc.RootElement;
        var orderId = GetString(root, "orderId");
        var status = ParseOrderStatus(GetString(root, "orderStatus"));
        var avgPrice = GetDecimal(root, "averageTradedPrice", "price");
        var filledQty = (int)GetLong(root, "filledQty");
        var err = GetString(root, "omsErrorDescription");

        return new OrderResult(
            status is BrokerOrderStatus.Traded or BrokerOrderStatus.Pending or BrokerOrderStatus.Transit or BrokerOrderStatus.PartTraded,
            correlationId,
            orderId,
            status,
            avgPrice > 0m ? avgPrice : null,
            filledQty,
            string.IsNullOrWhiteSpace(err) ? null : err);
    }

    public async Task<IReadOnlyList<OrderUpdateEvent>> GetOrderBookAsync(CancellationToken ct = default)
    {
        using var lease = await _rateLimiters.DataLimiter.AcquireAsync(1, ct);
        if (!lease.IsAcquired) return [];

        using var req = CreateRequest(HttpMethod.Get, "/orders");
        using var resp = await _readClient.SendAsync(req, ct);
        await EnsureDhanSuccessAsync(resp, "GET /orders", ct);

        using var doc = await JsonDocument.ParseAsync(await resp.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
        if (doc.RootElement.ValueKind != JsonValueKind.Array) return [];

        var list = new List<OrderUpdateEvent>();
        foreach (var el in doc.RootElement.EnumerateArray())
        {
            list.Add(new OrderUpdateEvent(
                GetString(el, "orderId"),
                NullIfEmpty(GetString(el, "correlationId")),
                GetString(el, "securityId"),
                GetString(el, "transactionType").Equals("SELL", StringComparison.OrdinalIgnoreCase) ? OrderSide.Sell : OrderSide.Buy,
                ParseOrderStatus(GetString(el, "orderStatus")),
                GetDecimal(el, "averageTradedPrice"),
                (int)GetLong(el, "filledQty"),
                (int)GetLong(el, "remainingQuantity"),
                NullIfEmpty(GetString(el, "omsErrorDescription")),
                _clock.UtcNow));
        }
        return list;
    }

    private async Task EnsureDhanSuccessAsync(HttpResponseMessage resp, string operation, CancellationToken ct)
    {
        if (resp.IsSuccessStatusCode) return;

        var errBody = await ReadErrorBodySafeAsync(resp, ct);
        _logger.LogError("Dhan {Operation} failed with HTTP {Status}: {Body}", operation, (int)resp.StatusCode, errBody);
        throw new HttpRequestException(
            $"Dhan {operation} failed with HTTP {(int)resp.StatusCode} ({resp.ReasonPhrase}): {errBody}",
            inner: null,
            statusCode: resp.StatusCode);
    }

    private static async Task<string> ReadErrorBodySafeAsync(HttpResponseMessage resp, CancellationToken ct)
    {
        try
        {
            var body = await resp.Content.ReadAsStringAsync(ct);
            if (string.IsNullOrWhiteSpace(body)) return "<empty body>";
            body = body.ReplaceLineEndings(" ").Trim();
            return body.Length > 500 ? body[..500] + "..." : body;
        }
        catch (Exception ex)
        {
            return $"<unreadable error body: {ex.Message}>";
        }
    }

    private HttpRequestMessage CreateRequest(HttpMethod method, string relativePath, object? body = null)
    {
        var baseUrl = _options.RestBaseUrl.TrimEnd('/');
        var req = new HttpRequestMessage(method, $"{baseUrl}{relativePath}");
        req.Headers.TryAddWithoutValidation("Accept", "application/json");
        req.Headers.TryAddWithoutValidation("access-token", _options.AccessToken);
        req.Headers.TryAddWithoutValidation("client-id", _options.ClientId);
        if (body is not null)
        {
            req.Content = JsonContent.Create(body, options: JsonOptions);
        }
        return req;
    }

    private static OptionStrikeData ParseStrikeLeg(JsonElement leg, decimal strikePrice, OptionType optionType)
    {
        OptionGreeks? greeks = null;
        if (leg.TryGetProperty("greeks", out var g) && g.ValueKind == JsonValueKind.Object)
        {
            greeks = new OptionGreeks(
                GetDecimal(g, "delta"),
                GetDecimal(g, "theta"),
                GetDecimal(g, "gamma"),
                GetDecimal(g, "vega"));
        }

        return new OptionStrikeData(
            GetString(leg, "security_id"),
            strikePrice,
            optionType,
            GetDecimal(leg, "last_price"),
            GetDecimal(leg, "average_price"),
            GetDecimal(leg, "implied_volatility"),
            GetLong(leg, "oi"),
            GetLong(leg, "previous_oi"),
            GetLong(leg, "volume"),
            GetDecimal(leg, "top_bid_price"),
            (int)GetLong(leg, "top_bid_quantity"),
            GetDecimal(leg, "top_ask_price"),
            (int)GetLong(leg, "top_ask_quantity"),
            GetDecimal(leg, "previous_close_price"),
            greeks);
    }

    public static IReadOnlyList<Candle> ParseChartArrays(JsonElement root, string securityId, CandleTimeframe timeframe)
    {
        if (!root.TryGetProperty("timestamp", out var tsArr) || tsArr.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var openArr = root.GetProperty("open");
        var highArr = root.GetProperty("high");
        var lowArr = root.GetProperty("low");
        var closeArr = root.GetProperty("close");
        var volArr = root.TryGetProperty("volume", out var v) ? v : default;

        var count = tsArr.GetArrayLength();
        var candles = new List<Candle>(count);

        for (var i = 0; i < count; i++)
        {
            if (!TryParseChartTimestamp(tsArr[i], out var openTimeUtc))
            {
                continue;
            }
            var open = openArr[i].GetDecimal();
            var high = highArr[i].GetDecimal();
            var low = lowArr[i].GetDecimal();
            var close = closeArr[i].GetDecimal();
            var volume = volArr.ValueKind == JsonValueKind.Array && i < volArr.GetArrayLength()
                ? (long)Math.Max(0, volArr[i].GetDouble())
                : 0L;

            candles.Add(new Candle(securityId, timeframe, open, high, low, close, volume, openTimeUtc, IsClosed: true));
        }

        return candles;
    }

    private static bool TryParseChartTimestamp(JsonElement value, out DateTime openTimeUtc)
    {
        openTimeUtc = default;

        if (value.ValueKind == JsonValueKind.String)
        {
            var text = value.GetString();
            if (string.IsNullOrWhiteSpace(text)) return false;

            if (long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedEpoch))
            {
                return TryConvertEpoch(parsedEpoch, out openTimeUtc);
            }

            var hasExplicitOffset = text.EndsWith('Z')
                || text.EndsWith('z')
                || System.Text.RegularExpressions.Regex.IsMatch(text, @"[+-]\d{2}:?\d{2}$", System.Text.RegularExpressions.RegexOptions.CultureInvariant);
            if (hasExplicitOffset && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsedDateTime))
            {
                openTimeUtc = parsedDateTime.UtcDateTime;
                return true;
            }

            if (DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var localDateTime))
            {
                openTimeUtc = localDateTime.Kind == DateTimeKind.Utc
                    ? localDateTime
                    : IstTime.ToUtc(DateTime.SpecifyKind(localDateTime, DateTimeKind.Unspecified));
                return true;
            }

            return false;
        }

        if (value.ValueKind == JsonValueKind.Number)
        {
            if (value.TryGetInt64(out var epoch))
            {
                return TryConvertEpoch(epoch, out openTimeUtc);
            }

            // DhanHQ v2 returns chart timestamps in scientific notation (e.g. 1.7978247E9).
            if (value.TryGetDouble(out var epochDouble) && double.IsFinite(epochDouble))
            {
                return TryConvertEpoch((long)Math.Round(epochDouble), out openTimeUtc);
            }
        }

        return false;
    }

    private static bool TryConvertEpoch(long epoch, out DateTime openTimeUtc)
    {
        try
        {
            var seconds = epoch >= 100_000_000_000L || epoch <= -100_000_000_000L ? epoch / 1000 : epoch;
            openTimeUtc = DateTimeOffset.FromUnixTimeSeconds(seconds).UtcDateTime;
            return true;
        }
        catch (ArgumentOutOfRangeException)
        {
            openTimeUtc = default;
            return false;
        }
    }

    public static string MapOrderType(OrderType type) => type switch
    {
        OrderType.Market => "MARKET",
        OrderType.Limit => "LIMIT",
        OrderType.StopLoss => "STOP_LOSS",
        OrderType.StopLossMarket => "STOP_LOSS_MARKET",
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, "Unsupported order type")
    };

    public static BrokerOrderStatus ParseOrderStatus(string? raw) => (raw ?? string.Empty).Trim().ToUpperInvariant() switch
    {
        "PENDING" => BrokerOrderStatus.Pending,
        "TRANSIT" => BrokerOrderStatus.Transit,
        "TRADED" => BrokerOrderStatus.Traded,
        "PART_TRADED" or "PARTTRADED" => BrokerOrderStatus.PartTraded,
        "CANCELLED" or "CANCELED" => BrokerOrderStatus.Cancelled,
        "REJECTED" => BrokerOrderStatus.Rejected,
        "EXPIRED" => BrokerOrderStatus.Expired,
        _ => BrokerOrderStatus.Unknown
    };

    private static string GetString(JsonElement el, string prop)
    {
        if (!el.TryGetProperty(prop, out var val)) return string.Empty;
        return val.ValueKind switch
        {
            JsonValueKind.String => val.GetString() ?? string.Empty,
            JsonValueKind.Number => val.GetRawText(),
            _ => string.Empty
        };
    }

    private static decimal GetDecimal(JsonElement el, params string[] props)
    {
        foreach (var prop in props)
        {
            if (el.TryGetProperty(prop, out var val))
            {
                if (val.ValueKind == JsonValueKind.Number && val.TryGetDecimal(out var dec)) return dec;
                if (val.ValueKind == JsonValueKind.String && decimal.TryParse(val.GetString(), NumberStyles.Any, CultureInfo.InvariantCulture, out var parsed)) return parsed;
            }
        }
        return 0m;
    }

    private static long GetLong(JsonElement el, params string[] props)
    {
        foreach (var prop in props)
        {
            if (el.TryGetProperty(prop, out var val))
            {
                if (val.ValueKind == JsonValueKind.Number && val.TryGetInt64(out var l)) return l;
                if (val.ValueKind == JsonValueKind.Number && val.TryGetDouble(out var d)) return (long)d;
            }
        }
        return 0L;
    }

    private static string? NullIfEmpty(string s) => string.IsNullOrWhiteSpace(s) ? null : s;

    public async Task<IReadOnlyDictionary<string, DhanEquityQuote>> GetEquityMarketQuotesAsync(
        IReadOnlyCollection<string> securityIds,
        CancellationToken ct = default)
    {
        var result = new Dictionary<string, DhanEquityQuote>(StringComparer.OrdinalIgnoreCase);
        var numericIds = securityIds
            .Select(s => int.TryParse(s?.Trim(), out var id) ? id : 0)
            .Where(id => id > 0)
            .Distinct()
            .Take(1000)
            .ToArray();
        if (numericIds.Length == 0 || string.IsNullOrWhiteSpace(_options.AccessToken))
        {
            return result;
        }

        try
        {
            using var req = CreateRequest(HttpMethod.Post, "/marketfeed/quote", new { NSE_EQ = numericIds });
            using var resp = await _readClient.SendAsync(req, ct);
            await EnsureDhanSuccessAsync(resp, "POST /marketfeed/quote", ct);
            using var doc = await JsonDocument.ParseAsync(await resp.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
            if (!doc.RootElement.TryGetProperty("data", out var dataEl) || dataEl.ValueKind != JsonValueKind.Object)
                return result;

            if (!dataEl.TryGetProperty("NSE_EQ", out var eqEl) || eqEl.ValueKind != JsonValueKind.Object)
                return result;

            foreach (var prop in eqEl.EnumerateObject())
            {
                var q = prop.Value;
                if (q.ValueKind != JsonValueKind.Object) continue;

                var ltp = GetDecimal(q, "last_price", "ltp", "LTP");
                decimal open = 0m, high = 0m, low = 0m, close = 0m;
                if (q.TryGetProperty("ohlc", out var ohlc) && ohlc.ValueKind == JsonValueKind.Object)
                {
                    open = GetDecimal(ohlc, "open", "Open");
                    high = GetDecimal(ohlc, "high", "High");
                    low = GetDecimal(ohlc, "low", "Low");
                    close = GetDecimal(ohlc, "close", "Close", "prev_close");
                }
                var vol = GetLong(q, "volume", "vol");
                if (ltp > 0m || open > 0m || close > 0m)
                {
                    result[prop.Name] = new DhanEquityQuote(
                        prop.Name,
                        ltp > 0m ? ltp : close,
                        open,
                        high,
                        low,
                        close,
                        vol > 0 ? vol : null);
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "DhanHQ /marketfeed/quote failed for {Count} equity instruments", numericIds.Length);
        }

        return result;
    }
}
