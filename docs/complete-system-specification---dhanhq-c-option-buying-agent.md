# Complete Technical & Functional Specification: Autonomous NSE Option Buying & HITL Trading Agent (C# / .NET + DhanHQ v2)

**Document Version:** 1.0 (Final Master Specification)\
**Target Market:** National Stock Exchange of India (NSE — NIFTY 50 Index Options & F&O Basket)\
**Primary Broker:** DhanHQ (v2 API)\
**Core Runtime:** C# / .NET 8 or .NET 9 (ASP.NET Core Modular Monolith)\
**Execution Model:** Deterministic Signal Engine + Event-Driven AI Enrichment (Semantic Kernel) + Human-in-the-Loop (Telegram) + Automated Risk & Exit Management

---

## 1. System Overview & Architectural Philosophy

### 1.1 The Hybrid Architecture Principle

To guarantee sub-second market data processing, zero LLM hallucinations on pricing/indicators, and minimal operational cost, the system strictly decouples **deterministic computation** from **agentic reasoning**:

1. **100% Deterministic Hot Path:** Continuous WebSocket ingestion, binary packet decoding, 5-minute OHLCV candle aggregation, technical indicator computation, strategy rule evaluation, dynamic strike selection, and exit monitoring execute in pure C# with zero LLM calls.
2. **Event-Driven AI Enrichment:** **Microsoft Semantic Kernel** is invoked *only* when a deterministic strategy emits a valid `SignalEvent` and `DynamicStrikeSelector` selects a liquid contract. The agent inspects account margin, open exposure, and broader index/VIX context to produce a concise 3-bullet Trade Proposal.
3. **Strict Human-in-the-Loop (HITL) & Pre-Trade Risk Gate:** No live order is ever dispatched without explicit user confirmation via Telegram inline buttons, followed immediately by a second deterministic safety gate (TTL expiry, live slippage tolerance, Redis idempotency lock, and daily drawdown limits).

### 1.2 High-Level System Architecture

```text
+-----------------------------------------------------------------------------------------+
|                         ASP.NET Core Modular Monolith (.NET 8/9)                        |
|                                                                                         |
|  [1. DhanMarketFeedWorker] ---> Channel<Tick> ---> [2. CandleAggregator & RingBuffers]  |
|   (wss://api-feed.dhan.co)                          (1m / 5m OHLCV + Morning Warm-up)   |
|                                                                     |                   |
|                                                                CandleClose              |
|                                                                     v                   |
|  [4. DynamicStrikeSelector] <--- SignalEvent <--- [3. VSqueezeOptionStrategy]           |
|   (POST /v2/optionchain)                           (Skender.Stock.Indicators)           |
|   - Gamma-to-Decay Score                           - TTM Squeeze + VWAP + RVOL          |
|   - Regime Delta Band                              - Time Window & 5D VIX-Slope         |
|              |                                                                          |
|        SelectedContract                                                                 |
|              v                                                                          |
|  [5. Semantic Kernel Agent] ---> [6. Telegram HITL Bot] <--- User Tap [Approve/Reject]  |
|   - PortfolioPlugin               (Inline Keyboards)          (Secured Webhook)         |
|   - MarketContextPlugin                                              |                  |
|   - 5s Timeout + Fallback                                            v                  |
|                                                        [7. PreTradeRiskGate]            |
|                                                         - Redis Idempotency Lock        |
|                                                         - TTL & <= 3% Slippage Check    |
|                                                         - Daily Loss & Margin Check     |
|                                                                      |                  |
|                                                                      v                  |
|  [9. AdaptivePositionMonitor] <--- Order Fill <--- [8. Execution Adapter]               |
|   (wss://api-order-update.dhan.co)                  (DhanLiveAdapter / PaperAdapter)    |
|   - Dual SL (Struct + Hard 15-18%)                  (POST /v2/orders w/ correlationId)  |
|   - Adaptive Time Stop (15m / 20m)                                                      |
|   - T1 (50% + BE) & 9 EMA Runner Trail                                                  |
|   - 15:15 IST Hard Square-Off                                                           |
+-----------------------------------------------------------------------------------------+
                 |                                                     |
                 +------------> [PostgreSQL & Redis] <-----------------+
```

---

## 2. Technology Stack & NuGet Dependencies

| Layer | Technology / Package | Exact Purpose |
| :--- | :--- | :--- |
| **Core Runtime** | `.NET 8.0` / `.NET 9.0` (`ASP.NET Core`) | Hosts `BackgroundService` workers and Minimal API webhooks in one container. |
| **WebSockets & Concurrency** | `System.Net.WebSockets.ClientWebSocket`, `System.Threading.Channels`, `System.Buffers.Binary.BinaryPrimitives` | Zero-allocation binary tick decoding and backpressure-safe bounded pipelines. |
| **Technical Indicators** | `Skender.Stock.Indicators` | Production-tested Bollinger Bands, Keltner Channels, Session VWAP, EMA, and ATR. |
| **AI Agent Orchestration** | `Microsoft.SemanticKernel` | Native C# LLM tool-calling (`[KernelFunction]`), structured JSON output, and timeouts. |
| **Messaging / HITL** | `Telegram.Bot` | Strongly typed inline keyboards, webhook verification, and `/kill` / `/status` commands. |
| **Primary Database** | **PostgreSQL 16** + `Npgsql.EntityFrameworkCore.PostgreSQL` (or `Dapper`) | Durable persistence for `TradeProposal`, `OrderAuditLog`, and `StrategySignalLog`. |
| **Cache & Distributed Locks** | **Redis 7** (`StackExchange.Redis`) | Live LTP cache, distributed idempotency locks, symbol cooldowns, daily P&L, and kill-switch flag. |
| **HTTP & Resilience** | `Microsoft.Extensions.Http.Resilience` (Polly) + `System.Threading.RateLimiting` | Token-bucket rate limiting for DhanHQ APIs; retries on read endpoints only (never on order POST). |
| **Observability** | `Serilog.AspNetCore` + OpenTelemetry | Structured JSON logging tracking Tick $\rightarrow$ Signal $\rightarrow$ Telegram $\rightarrow$ Fill latency. |
| **Hosting** | Docker Compose on **Azure Central India** or **AWS Mumbai (`ap-south-1`)** | Minimizes latency to NSE/DhanHQ gateways and provides a dedicated static outbound IP. |

---

## 3. Solution & Project Structure (Modular Monolith)

The `.NET` solution enforces strict dependency boundaries: `Domain` has zero external dependencies, and `Strategies` has zero dependency on AI, Telegram, or Broker HTTP clients.

```text
DhanTradingAgent.sln
├── src/
│   ├── TradingAgent.Domain/            # Pure records, enums, risk configs, interfaces (Zero external deps)
│   ├── TradingAgent.DhanClient/        # DhanHQ v2 REST client, Binary WebSocket decoder, ScripMaster loader
│   ├── TradingAgent.MarketData/        # Channel<Tick> pipeline, 1m/5m CandleAggregator, RingBuffers, Warm-up
│   ├── TradingAgent.Strategies/        # VSqueezeOptionStrategy (Skender), Time/VIX-Slope filters, OI filter
│   ├── TradingAgent.Agent/             # Semantic Kernel setup, LLM prompts, C# KernelFunction plugins
│   ├── TradingAgent.Execution/         # DynamicStrikeSelector, PreTradeRiskGate, AdaptivePositionMonitor,
│   │                                   # PaperExecutionAdapter, DhanLiveExecutionAdapter
│   ├── TradingAgent.Infrastructure/    # PostgreSQL DbContext/Repositories, Redis service, Telegram.Bot client
│   └── TradingAgent.Host/              # ASP.NET Core Program.cs, Telegram Webhook, /kill, Scheduled Jobs
└── tests/
    ├── TradingAgent.UnitTests/         # Squeeze math, DynamicStrikeSelector, RiskGate, Binary parser tests
    └── TradingAgent.Backtest/          # DhanHQ Historical 5m Futures + Rolling Option replay harness
```

---

## 4. Functional & Quantitative Trading Strategy Specification

### 4.1 Core Edge: V-Squeeze + VWAP Momentum + OI Unwinding

Option buying is structurally negative-theta. Approximately 50%–70% of NSE intraday sessions are range-bound or choppy. This strategy stays flat during chop and fires **only** when three forces align:

1. **Volatility Compression (TTM Squeeze):** Coiled energy ready to expand.
2. **Institutional Breakout:** Price + Relative Volume (RVOL) breaking out of the squeeze range in alignment with Session VWAP and 20 EMA.
3. **Forced Short-Covering (OI Unwinding):** Trapped option writers covering positions, accelerating Gamma expansion faster than Theta decay.

### 4.2 Universe & Chart Separation

* **Primary Instrument:** NIFTY 50 Index Options (Lot Size: 65, dynamically synced from Dhan Scrip Master).
* **Optional Basket:** High-liquidity NSE F&O stocks (`RELIANCE`, `HDFCBANK`, `ICICIBANK`, `SBIN`, `INFY`, `TCS`, `TATAMOTORS`).
* **Signal Generation Chart:** Compute all technical indicators strictly on **Current-Month Underlying Futures** (e.g., `NIFTY FUT`) for true traded volume and Session VWAP—never on the option premium chart.
* **Execution Instrument:** Selected dynamically by `DynamicStrikeSelector` from the live DhanHQ Option Chain.

### 4.3 Market Regime, Time & VIX-Slope Filters (Hard Gates)

Every candidate signal must pass these deterministic gates before proceeding:

1. **Active Entry Windows (IST):**
   * **Morning Expansion:** `09:30:00 – 11:15:00 IST` (skips `09:15–09:30` opening auction noise).
   * **Afternoon Trend:** `13:30:00 – 14:45:00 IST`.
   * **Hard Dead Zone (No New Entries):** `11:15:01 – 13:29:59 IST` and after `14:45:00 IST`.
2. **Static India VIX Guardrail:**
   * $\text{VIX} < 11.0$: Block trades or reduce calculated lot size by 50% (insufficient follow-through).
   * $\text{VIX} > 24.0$: Halve calculated lot size and widen structural stops to absorb intraday whipsaws.
3. **Dynamic 5-Day VIX-Slope Filter (Vega-Drag Protection):**

   $$
   \Delta \text{VIX}_{5d} = \text{VIX}_{t-1} - \text{VIX}_{t-6}
   $$
   * When $\Delta \text{VIX}_{5d} < 0$ (IV compression regime), `DynamicStrikeSelector` shifts to deeper ITM strikes (reducing Vega exposure), tightens the Time Stop to **15 minutes**, and lowers Target 1 from **$1:1.5$ to $1:1.25$ R:R**.

### 4.4 Deterministic Entry Rules (5-Minute Futures Candles)

Evaluated strictly on every **5-minute Futures candle close**:

#### Long Entry (Buy Call — `CE`)

1. **Volatility Squeeze:** Bollinger Bands $(20, 2.0)$ must have been strictly inside Keltner Channels $(20, 1.5 \times \text{ATR}_{20})$ for at least **3 consecutive candles** within the last 6 bars (`i-6` to `i-1`). Record `SqueezeHigh` = highest high of the squeeze bars.
2. **Directional Breakout:**
   * Candle closes **above Session VWAP** (resets daily at `09:15 IST`), **above 20 EMA**, and **above `SqueezeHigh`**.
   * **Candle Quality:** Close is in the top 30% of the candle range:

     $$
     \frac{\text{Close} - \text{Low}}{\text{High} - \text{Low}} \ge 0.70
     $$
3. **Volume Surge (RVOL):**

   $$
   \text{RVOL} = \frac{\text{Current Candle Volume}}{\text{SMA}_{20}(\text{Volume})} \ge 1.8
   $$
4. **DhanHQ Option Chain Catalyst (15-Min OI Unwinding):**
   * At ATM and $+1$ OTM Call strikes over the last 15 minutes: **Call OI Change $< 0$** (short-covering) **OR** Put OI addition outpaces Call OI addition by $\ge 1.5\times$.

#### Short Entry (Buy Put — `PE`)

* Exact mirror: Squeeze release closing **below Session VWAP**, **below 20 EMA**, and **below `SqueezeLow`**; close in bottom 30% of candle range ($\le 0.30$); $\text{RVOL} \ge 1.8$; and **Put OI unwinding** (or Call OI addition $\ge 1.5\times$ Put OI addition).

### 4.5 Auto Strike Selection (`DynamicStrikeSelector`)

When a `SignalEvent` fires, `DynamicStrikeSelector` queries DhanHQ `POST /v2/optionchain` and selects the optimal contract using a **Regime Matrix** + **Gamma-to-Decay Efficiency Score**.

#### Regime Matrix (Evaluated in Priority Order)

| Priority | Regime Condition | Target $|\Delta|$ Band | Expiry Rule | Coupled Time Stop | Hard SL | Purpose | | :--- | :--- | :--- | :--- | :--- | :--- | :--- | | **1** | **Expiry Risk** ($\text{DTE} < 2$ trading days) | `0.58 – 0.65` (ITM-1) | **Next Weekly** | **15 min** ($+7\%$ req.) | **$-15\%$** | Eliminates 0-DTE/1-DTE theta cliff & gamma whipsaws. | | **2** | **VIX-Decay** ($\Delta \text{VIX}_{5d} < 0$) | `0.62 – 0.70` (ITM-1/2) | Current Weekly | **15 min** ($+7\%$ req.) | **$-15\%$** | Cuts Vega exposure during IV crush; limits Time-Stop bleed. | | **3** | **Explosive Expansion** ($\Delta \text{VIX}_{5d} \ge 0$, $\text{RVOL} \ge 2.2\times$) | `0.48 – 0.55` (ATM) | Current Weekly | **20 min** ($+10\%$ req.) | **$-18\%$** | Maximizes Gamma ROI on fast trend days. | | **4** | **Standard Breakout** ($\Delta \text{VIX}_{5d} \ge 0$, $\text{RVOL} \in [1.8, 2.2)$) | `0.56 – 0.63` (ITM-1) | Current Weekly | **20 min** ($+8\%$ req.) | **$-16\%$** | Balances Gamma upside with lower Theta drag. |

#### Pre-Score Liquidity & Spread Gates

Disqualify any strike where:

* `OpenInterest < 50,000` (configurable per underlying)
* `LastPrice <= 0` or `Greeks == null`
* `(TopAskPrice - TopBidPrice) / LastPrice > 0.005` ($0.5\%$ max bid-ask spread)

#### Gamma-to-Decay Efficiency Score

Rank all qualifying strikes in the regime's Delta band (with fallback band `[0.48, 0.72]` if empty) by:

$$
\text{Efficiency Score} = \frac{|\Delta| \times (1 + \Gamma \cdot \text{ATR}_{5\text{m}}) \times 100}{\text{LTP} \times \left(|\Theta_{\text{daily}}| + 1.5 \cdot |\mathcal{V}| \cdot \max(0, -\Delta\text{VIX}_{5d}) + 0.0001\right)}
$$

Select the strike with the highest score.

### 4.6 Exit, Stop-Loss & Adaptive Time-Stop Architecture

Managed automatically by `AdaptivePositionMonitor` once an order fills:

1. **Dual Stop-Loss (Whichever Triggers First):**
   * **Structural SL (Futures):** Below breakout candle low or Session VWAP (for CE); above breakout candle high or Session VWAP (for PE).
   * **Hard Premium SL (Option):** Broker-resident SL-M order set at `FillPrice * (1 - SelectedContract.HardSlPct)` (`15%–18%`).
2. **Adaptive Time Stop:**
   * Armed at fill time for `SelectedContract.TimeStopMinutes` (`15` or `20` mins).
   * If T1 has not been hit and current option return is `< SelectedContract.TimeStopTargetPct` (`+7%` to `+10%`) when the timer expires, immediately exit at market.
3. **Scaling & Trailing:**
   * **Target 1 (50% Qty):** Book half at **$1:1.5$ R:R** (Normal/Expansion) or **$1:1.25$ R:R** (VIX-Decay/Expiry). Immediately modify the remaining 50% SL order to **Breakeven (`FillPrice`)**.
   * **Runner (50% Qty):** Trail on every 5-min Futures candle close using the **9 EMA** (exit if Futures closes below 9 EMA for CE, or above 9 EMA for PE).
4. **Hard Intraday Square-Off (`15:15:00 IST`):** Automatically close all open positions and cancel pending orders at `15:15 IST`. Never carry breakout options overnight.

### 4.7 Position Sizing & Daily Circuit Breakers

* **Fixed Risk Per Trade ($1.5\%$ of Capital):**

  $$
  \text{Lots} = \max\left(1, \left\lfloor \frac{\text{Capital} \times 0.015}{(\text{LTP} \times \text{HardSlPct}) \times \text{LotSize}} \right\rfloor\right)
  $$
* **Daily Lockouts:**
  * **Max 2 Consecutive Losing Trades** in a session $\rightarrow$ halt new signals until next trading day.
  * **Max Daily Drawdown of $4.0\%$** (realized + unrealized) $\rightarrow$ auto-trigger `/kill` lock.
  * **Symbol Cooldown:** `30 minutes` after any stopped-out trade on the same underlying.

---

## 5. DhanHQ v2 Broker Integration Specification

### 5.1 Endpoints & WebSocket Streams

| Function | Method & Endpoint | Notes |
| :--- | :--- | :--- |
| **Scrip Master** | `GET https://images.dhan.co/api-data/api-scrip-master.csv` | Downloaded daily at `08:30 IST`; caches Futures & Options `securityId`, expiry dates, and lot sizes. |
| **Profile / Token Check** | `GET https://api.dhan.co/v2/profile` | Pinged at `08:40 IST` daily; triggers urgent Telegram alert if token is expired. |
| **Live Market Feed** | `wss://api-feed.dhan.co?version=2&token={TOKEN}&clientId={ID}&authType=2` | Binary Little-Endian packets. Subscribe to Futures (Full/Quote mode) + active option contracts. |
| **Option Chain** | `POST https://api.dhan.co/v2/optionchain` | Returns live strike-wise `LTP`, `OI`, `previous_oi`, `top_bid_price`, `top_ask_price`, `IV`, and `greeks`. |
| **Intraday History** | `POST https://api.dhan.co/v2/charts/intraday` | Used for `09:15 IST` 20-bar indicator warm-up and 90-day Futures backtesting. |
| **Rolling Options** | `POST https://api.dhan.co/v2/charts/rollingoption` | Used by `TradingAgent.Backtest` for exact historical ATM/ITM option OHLCV. |
| **Funds & Margin** | `GET https://api.dhan.co/v2/fundlimit` | Checked before proposing a trade and inside `PreTradeRiskGate`. |
| **Place Order** | `POST https://api.dhan.co/v2/orders` | Always pass `ProposalId` as `correlationId`. |
| **Order Reconciliation** | `GET https://api.dhan.co/v2/orders/external/{correlationId}` | Called if `POST /v2/orders` times out—**never blindly retry order placement**. |
| **Order Updates** | `wss://api-order-update.dhan.co` | Real-time fill notifications, average fill price, and rejection reasons. |

### 5.2 Engineering Rules for DhanHQ

* **Binary Decoding:** Parse incoming WebSocket frames using `ReadOnlySpan<byte>` and `BinaryPrimitives.ReadSingleLittleEndian` / `ReadInt32LittleEndian`.
* **Reconnect & Heartbeat:** Implement exponential backoff (`1s, 2s, 4s, 8s, max 30s`) on WebSocket disconnect and a 15-second heartbeat watchdog. Re-subscribe to all active `securityId`s immediately upon reconnect.
* **Rate Limiting:** Apply `System.Threading.RateLimiting.TokenBucketRateLimiter` to all REST calls (strictly respecting DhanHQ's per-second order and Option Chain polling limits).

---

## 6. Domain Models, Database Schema & HITL State Machine

### 6.1 Core Domain Records (`TradingAgent.Domain`)

* **`Tick`**: `SecurityId`, `Ltp`, `Volume`, `LastTradedTimeUtc`, `Bid`, `Ask`
* **`Candle`**: `SecurityId`, `Timeframe`, `Open`, `High`, `Low`, `Close`, `Volume`, `OpenTimeUtc`, `IsClosed`
* **`SignalEvent`**: `SignalId`, `StrategyName`, `Underlying`, `Direction (LongCE/ShortPE)`, `FuturesPrice`, `StructuralSlFutures`, `Rvol`, `Atr5m`, `Vix5DaySlope`, `GeneratedAtUtc`
* **`SelectedContract`**: `SecurityId`, `StrikePrice`, `Direction`, `UseNextWeeklyExpiry`, `Ltp`, `Delta`, `Gamma`, `Theta`, `Vega`, `EfficiencyScore`, `RecommendedLots`, `TimeStopMinutes`, `TimeStopTargetPct`, `HardSlPct`, `SelectionReason`
* **`TradeProposal`**: `ProposalId`, `SignalId`, `Contract (JSONB)`, `Quantity`, `EntryPrice`, `HardSlPrice`, `Target1Price`, `AiConfidenceScore`, `AiRationale`, `Status`, `CreatedAtUtc`, `ExpiresAtUtc`

### 6.2 `TradeProposal` State Machine (PostgreSQL)

Every proposal transitions strictly through these states:

1. **`CREATED`**: Strategy fired + `DynamicStrikeSelector` chose contract + Semantic Kernel enriched rationale.
2. **`NOTIFIED`**: Pushed to Telegram with inline buttons; TTL timer started (`ExpiresAtUtc = CreatedAtUtc + 3 minutes`).
3. **`APPROVED` / `REJECTED` / `EXPIRED`**:
   * `APPROVED`: Owner tapped `[Approve]` or `[Half Qty]` before `ExpiresAtUtc`.
   * `REJECTED`: Owner tapped `[Reject]`.
   * `EXPIRED`: Background sweeper or webhook detected `UtcNow > ExpiresAtUtc`.
4. **`ABORTED_BY_RISK_GATE`**: User approved, but `PreTradeRiskGate` blocked execution (e.g., live slippage $> 3\%$, insufficient margin, or daily loss limit breached).
5. **`EXECUTING` $\rightarrow$ `FILLED` / `FAILED`**: Dispatched to DhanHQ with `correlationId = ProposalId` and reconciled via `wss://api-order-update.dhan.co`.

### 6.3 Redis Key Schema

* `lock:proposal:{proposalId}` — Distributed idempotency lock (`SET NX EX 30`) preventing double-tap duplicate orders.
* `cooldown:{underlying}` — 30-minute TTL key set after a stopped-out trade.
* `ltp:{securityId}` — Latest live tick LTP updated by `DhanMarketFeedWorker`.
* `risk:daily_pnl:{yyyyMMdd}` — Realized + unrealized session P&L.
* `risk:daily_losses:{yyyyMMdd}` — Consecutive loss counter.
* `system:halted` — Boolean kill-switch flag set by `/kill` or 4% drawdown circuit breaker.

---

## 7. AI Agentic Layer (Microsoft Semantic Kernel)

Invoked **only** after `VSqueezeOptionStrategy` and `DynamicStrikeSelector` produce a valid setup.

* **Read-Only C# `[KernelFunction]` Plugins:**
  1. `DhanPortfolioPlugin`: Returns available margin (`GET /v2/fundlimit`), current open positions, and today's realized/unrealized P&L.
  2. `MarketContextPlugin`: Returns Nifty 50 / Bank Nifty intraday % change, VWAP position, and India VIX 5-day slope.
  3. `NewsPlugin` *(Optional)*: Checks recent breaking headlines or NSE corporate announcements for F&O stock signals.
* **Structured Output Contract (JSON):**

  ```json
  {
    "approvedForNotification": true,
    "confidenceScore": 8,
    "summaryRationale": [
      "Nifty Futures broke 4-bar TTM Squeeze above VWAP on 2.3x RVOL",
      "ATM Call OI unwound -8.4% in last 15m confirming short-covering",
      "VIX 5D slope -1.35: ITM-1 selected to minimize Vega drag"
    ]
  }
  ```
* **Latency & Fallback Guardrail:** Enforce a hard **5-second `CancellationToken` timeout** on the LLM call. If the LLM times out or errors, fall back deterministically and still send the Telegram card with `"AI Context unavailable (timeout) — Deterministic signal valid"`.

---

## 8. Telegram HITL Interface & Pre-Trade Risk Gate

### 8.1 Security & Commands

* **Webhook Endpoint:** `POST /api/telegram/webhook`
* **Authentication:** Verify `X-Telegram-Bot-Api-Secret-Token` header AND strictly assert `update.CallbackQuery.From.Id == ConfiguredOwnerChatId` (drop all unauthorized traffic silently).
* **Supported Commands:**
  * `/kill` — Immediately sets `system:halted = true` in Redis, cancels all pending DhanHQ orders, squares off all open intraday positions, and confirms on Telegram.
  * `/status` — Returns WebSocket health, active positions, daily P&L, VIX regime, and `EXECUTION_MODE`.

### 8.2 Telegram Trade Proposal Card Format

```text
[BUY PE] NIFTY 25750 PE (ITM-1) | V-Squeeze + OI Unwinding
Entry: ₹182.50 | Hard SL: ₹155.10 (-15%) | T1: ₹216.70 (+18.75%)
Qty: 130 (2 Lots) | Max Risk: ₹3,562 (1.5% Capital)
Time Stop: 15 mins (+7% req.) | Expires in: 3 mins

Strike Rationale:
ITM-1/2 (VIX-Decay Protection) | Δ -0.64, Γ 0.0011, VIX 5D -1.35

AI Context (Score: 8/10):
- 4-bar Squeeze breakdown below VWAP on 2.1x RVOL
- Put OI unwinding detected at 25800/25750 strikes
- Margin available: ₹2,45,000 | Daily P&L: ₹0

[ Approve ]   [ Half Qty ]   [ Reject ]
```

### 8.3 Pre-Trade Risk Gate (Executed on `[Approve]` / `[Half Qty]`)

1. **Acquire Redis Lock:** `SET lock:proposal:{id} 1 NX EX 30`. If already locked, ignore duplicate tap.
2. **Verify State & TTL:** Confirm `Status == NOTIFIED` and `UtcNow <= ExpiresAtUtc`.
3. **Live Slippage Check:** Read live option LTP from `ltp:{securityId}` (or REST fallback):

   $$
   \text{Slippage \%} = \frac{|\text{CurrentLtp} - \text{ProposalEntryPrice}|}{\text{ProposalEntryPrice}} \times 100
   $$

   If `Slippage % > 3.0%`, mark `ABORTED_BY_RISK_GATE` and notify user on Telegram.
4. **Global Risk Checks:** Verify `system:halted == false`, `DailyLoss < 4%`, `ConsecutiveLosses < 2`, `OpenPositions < MaxOpenPositions`, and sufficient DhanHQ margin.
5. **Execute:** Dispatch order via `IExecutionAdapter` (`DhanLiveExecutionAdapter` or `PaperExecutionAdapter`) with `correlationId = ProposalId`.

---

## 9. Backtesting & Validation Protocol (`TradingAgent.Backtest`)

* **Data Pipeline:** Fetch 30–90 days of 5-minute NIFTY Futures candles (`POST /v2/charts/intraday`) and exact historical ATM/ITM option candles (`POST /v2/charts/rollingoption`).
* **Transaction Costs:** Deduct a minimum of **₹100 per lot per round-trip** (brokerage + STT + exchange charges + slippage).
* **Go-Live Acceptance Benchmarks:**
  * Profit Factor $> 1.6$
  * Win Rate $\ge 52\%$
  * Time-Stop Exit Ratio $< 40\%$ (if $> 45\%$, tighten RVOL threshold from $1.8\times$ to $2.2\times$).
* **Paper-to-Live Rule:** Run **10 consecutive live-market sessions** in `EXECUTION_MODE=PAPER` (with real Telegram approvals and live DhanHQ ticks) before enabling `EXECUTION_MODE=LIVE` with 1 lot.

---

## 10. Configuration, Deployment & Compliance

### 10.1 Required Environment Variables (`appsettings.json` / `.env`)

```env
EXECUTION_MODE=PAPER                  # Default ALWAYS PAPER; switch to LIVE explicitly
DHAN_CLIENT_ID=your_client_id
DHAN_ACCESS_TOKEN=your_daily_token
TELEGRAM_BOT_TOKEN=your_bot_token
TELEGRAM_SECRET_TOKEN=your_webhook_secret
TELEGRAM_OWNER_CHAT_ID=123456789
OPENAI_OR_GEMINI_API_KEY=your_llm_key
POSTGRES_CONNECTION_STRING=Host=postgres;Database=trading_agent;Username=trader;Password=...
REDIS_CONNECTION_STRING=redis:6379
CAPITAL_INR=200000
MAX_RISK_PER_TRADE_PCT=0.015
MAX_DAILY_DRAWDOWN_PCT=0.04
MAX_SLIPPAGE_PCT=0.03
PROPOSAL_TTL_SECONDS=180
```

### 10.2 Phased 5-Week Implementation Roadmap

* **Week 1 (Data & DhanHQ):** `.NET 8/9` solution, Docker Compose, `DhanScripMasterService` (`08:30 IST`), `DhanMarketFeedWorker` (binary WebSocket + `Channel<Tick>`), `CandleAggregator` + morning warm-up.
* **Week 2 (Strategy & Strike Selector):** `VSqueezeOptionStrategy` (`Skender.Stock.Indicators`), `DynamicStrikeSelector` (`POST /v2/optionchain`), VIX-Slope & Time filters, and `TradingAgent.Backtest` validation.
* **Week 3 (HITL & Risk Gate):** PostgreSQL/Redis state machine, `Telegram.Bot` webhook, `PreTradeRiskGate`, `AdaptivePositionMonitor`, and `PaperExecutionAdapter`.
* **Week 4 (AI Enrichment):** `Microsoft.SemanticKernel` setup, `DhanPortfolioPlugin`, `MarketContextPlugin`, 5-second timeout + fallback.
* **Week 5 (Live Execution & Hardening):** `DhanLiveExecutionAdapter`, `DhanOrderUpdateWorker`, `/kill` command, `08:40 IST` token health-check worker, Mumbai/Central India static-IP VM deployment, and 10-day Paper run.

### 10.3 Production & SEBI Compliance Checklist

* Dedicated **static outbound IP** on Azure Central India / AWS Mumbai whitelisted on DhanHQ.
* Default-safe `EXECUTION_MODE=PAPER` on container startup.
* Daily `08:40 IST` token health check + Telegram alert.
* Hard `/kill` switch tested in Paper Mode before live rollout.
* API call frequency and retail algorithmic order execution kept strictly aligned with DhanHQ API policies and current SEBI algorithmic trading guidelines.