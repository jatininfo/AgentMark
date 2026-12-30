# User Guide — How to Use AgentMark (DhanTradingAgent)

A practical day-to-day guide for operating the **AgentMark** autonomous NSE option buying & Human-in-the-Loop (HITL) trading agent.

> **Looking for installation, credentials, Docker, or Kubernetes steps?** See [ENVIRONMENT_SETUP.md](ENVIRONMENT_SETUP.md) and [K8S_LOCAL_DEPLOYMENT.md](K8S_LOCAL_DEPLOYMENT.md).

---

## 1. What This Application Does

AgentMark watches **NIFTY 50 Current-Month Futures** on 5-minute candles during NSE market hours, detects high-conviction breakout setups, selects the optimal liquid option contract from DhanHQ's live Option Chain, enriches the setup with concise AI context, and sends you a **Telegram approval card**.

**You stay in control of every entry:** no trade is ever placed until you tap **Approve** or **Half Qty** in Telegram. Once a trade fills, the agent automatically manages stops, time-stops, partial profit-booking, runner trailing, and the `15:15 IST` intraday square-off.

```text
Live Market Data (DhanHQ WebSocket)
  → 5m Futures Breakout + Squeeze + RVOL + 15m OI Unwinding
  → Dynamic Strike Selection (Regime Matrix + Liquidity Gates)
  → AI Context Summary (5s timeout, safe fallback if unavailable)
  → Telegram Proposal Card (3-minute approval window)
  → You tap [Approve] / [Half Qty] / [Reject]
  → Pre-Trade Risk Gate (slippage ≤ 3%, TTL, daily loss, cooldown, margin)
  → Order Placed (PAPER simulation or LIVE DhanHQ)
  → Automated Exit Management (Dual SL, Time Stop, T1 50% + BE, 9 EMA Trail, 15:15 Exit)
```

---

## 2. Your Daily Trading Workflow (IST Timeline)

Once the app is running (locally, via Docker Compose, Kubernetes, or on a cloud VM), follow this routine each trading day:

| Time (IST) | What the Agent Does Automatically | What You Should Do |
| :--- | :--- | :--- |
| **Before `08:30`** | Idle / waiting for market schedule | Refresh your daily `DHAN_ACCESS_TOKEN` on DhanHQ and restart the app if updated. |
| **`08:30`** | Downloads latest DhanHQ Scrip Master (syncs lot size, expiries, Futures `securityId`), refreshes India VIX & 5D slope, subscribes live feeds, and warms up 5m Futures candles. | Nothing (optional: check logs for successful warm-up). |
| **`08:40`** | Runs DhanHQ token health check (`GET /v2/profile`) and sends a Telegram message. | Confirm you see **`✅ DhanHQ Token OK`**. If you receive **`🚨 URGENT: Token health check FAILED`**, renew the token immediately before `09:15`. |
| **`09:15 – 09:30`** | Market opens; Session VWAP resets; Option Chain polling starts to build 15-minute OI unwinding history. Opening noise is skipped (no entries). | Optional: send `/status` in Telegram to verify `Market=UP` and `Orders=UP`. |
| **`09:30 – 11:15`** | **Morning Entry Window.** Evaluates every closed 5-min Futures candle for setups. | Keep Telegram notifications on. Review and respond to any proposal card within **3 minutes**. |
| **`11:15 – 13:30`** | **Midday Dead Zone.** No *new* entries are generated; any open position continues to be managed. | No action needed. |
| **`13:30 – 14:45`** | **Afternoon Entry Window.** Evaluates closed 5-min Futures candles again. | Review and respond to any proposal card within **3 minutes**. |
| **`14:45 – 15:15`** | No new entries; open positions continue to be managed. | Monitor any open runner. |
| **`15:15`** | **Hard Intraday Square-Off.** Automatically closes all open positions. Breakout options are never held overnight. | Confirm exit alert in Telegram and review daily P&L via `/status`. |

---

## 3. Reading a Telegram Trade Proposal Card

When all quantitative gates align, you receive a card formatted like this:

```text
[BUY PE] NIFTY 25750 PE (ITM-1) | V-Squeeze + OI Unwinding
Entry: ₹182.50 | Hard SL: ₹155.10 (-15%) | T1: ₹216.70 (+18.75%)
Qty: 130 (2 Lots) | Max Risk: ₹3,562 (~1.5% Capital)
Time Stop: 15 mins (+7% req.) | Expires in: 3 mins

Strike Rationale:
ITM-1/2 (VIX-Decay Protection) | Δ -0.64, Γ 0.0011, VIX 5D -1.35

AI Context (Score: 8/10):
- 4-bar Squeeze breakdown below VWAP on 2.1x RVOL
- Put OI unwinding detected at 25800/25750 strikes
- Margin available: ₹2,45,000 | Daily P&L: ₹0

[ Approve ]   [ Half Qty ]   [ Reject ]
```

### What Each Line Means
- **`[BUY CE]` / `[BUY PE]`**: Direction — buying a Call (`CE`) on bullish breakout or a Put (`PE`) on bearish breakdown.
- **`Entry`**: Option LTP at the moment the signal fired.
- **`Hard SL`**: Broker-side hard stop-loss level (`15%–18%` below entry depending on regime).
- **`T1`**: Target 1 price where half the quantity is booked (`1:1.5` R:R normally, or `1:1.25` R:R in Expiry/VIX-Decay regimes).
- **`Qty` & `Max Risk`**: Lot-sized position targeting ~`1.5%` of configured `CAPITAL_INR` (halved automatically when VIX `< 11` or `> 24`).
- **`Time Stop`**: If T1 hasn't been hit within `15` or `20` minutes and option return is below `+7%` to `+10%`, the agent exits automatically to stop theta bleed.
- **`Expires in: 3 mins`**: If you don't tap a button before TTL expires, the proposal automatically changes to `⌛ EXPIRED` and cannot be executed.
- **`Strike Rationale`**: Shows which market regime selected the strike and its Greeks (`Δ` Delta, `Γ` Gamma, and 5-day VIX slope).
- **`AI Context (Score: X/10)`**: Quick 3-bullet sanity check from the AI layer plus live available margin and daily P&L. *(Note: the AI never alters prices, strikes, or lot sizes.)*

### Inline Action Buttons
| Button | What Happens |
| :--- | :--- |
| **`Approve`** | Runs the Pre-Trade Risk Gate and executes the **full proposed quantity**. |
| **`Half Qty`** | Runs the Pre-Trade Risk Gate and executes **half the lots** (minimum 1 lot) — useful when you want reduced exposure. |
| **`Reject`** | Marks the proposal `REJECTED` immediately; no order is placed. |

> Tapping a button twice is safe — a 30-second distributed Redis lock prevents duplicate orders.

---

## 4. What Happens After You Tap Approve

1. **Pre-Trade Risk Gate runs immediately:**
   - Verifies proposal is still `NOTIFIED` and not past the 3-minute TTL.
   - Verifies system is not halted, underlying is not in 30-minute cooldown, daily loss `< 4%`, consecutive losses `< 2`, open positions `< MAX_OPEN_POSITIONS`.
   - Checks live slippage: if option LTP moved more than **`3.0%`** away from the card's `Entry` price, the trade is **automatically aborted** (`⛔ ABORTED BY RISK GATE`) to protect you from chasing.
	  - In `LIVE` mode, verifies available DhanHQ margin covers the order.
   - Verifies the proposal is assigned to the selected portfolio and that portfolio buying power and its optional risk cap can cover the requested risk.
2. **Entry Execution:**
   - In **`PAPER`** mode: simulates fill at the live Redis LTP (no real money or broker order).
   - In **`LIVE`** mode: sends order to DhanHQ with a unique `correlationId`. If a network timeout occurs, the agent **never blindly retries** — it queries DhanHQ by `correlationId` to reconcile whether the order actually went through.
   - Card updates to `✅ FILLED [...]` with actual fill price, Hard SL, and T1.
3. **Automated Position Management (no babysitting required):**
   - **Hard Premium SL** is placed immediately (`STOP_LOSS` SL-Limit by default on NSE options).
   - **Structural SL** watches every 5m Futures close (break below entry candle low / VWAP for CE, or above high / VWAP for PE). Whichever SL hits first exits the trade.
   - **Adaptive Time Stop** exits stagnant trades after `15` or `20` minutes if return is below `+7%` to `+10%`.
   - **Target 1 (`🎯 T1 HIT`):** Books 50% of lots (single-lot positions book 100%) and moves the remaining Hard SL to **Breakeven** (your entry price).
   - **Runner Trail:** Trails the remaining 50% on every 5m Futures close using the **9 EMA**.
   - **EOD Square-Off (`15:15 IST`):** Closes anything still open.
   - **Closing Alert (`📌 CLOSED [reason]`):** Reports exit reason, trade P&L, and updated daily P&L.

---

## 5. Portfolio Management

The dashboard's **Portfolios** page separates virtual trading capital from real Dhan-tracked trading. Every strategy, scanner, HITL, and broker trade is assigned to a portfolio before execution.

### Virtual portfolios

1. Open the dashboard and select **Portfolios**.
2. Create or select a portfolio with type **Virtual**.
3. Record starting capital with **Deposit**. Virtual portfolios start with zero cash; a deposit is required before a position can pass the buying-power gate.
4. Use **Withdraw** only for available cash. Withdrawals are rejected when they would make the portfolio cash balance negative.
5. Optionally set a portfolio risk cap. New positions are rejected when existing open risk plus the requested trade risk exceeds that cap.

Deposits and withdrawals are immutable, signed ledger entries with a balance-after snapshot, reference, timestamp, and creator. The portfolio summary combines ledger cash, open exposure, realized P&L, and Redis-backed unrealized P&L into equity and available buying power.

### Real portfolios

Select or create a **Real** portfolio when `EXECUTION_MODE=LIVE`. Real portfolios track Dhan orders and fills internally; they do not move broker funds through the dashboard. Confirm Dhan positions and fills before switching modes, and keep the dashboard authentication token enabled before exposing the API.

The current dashboard uses the `default` owner key for one account. Portfolio records already retain an owner key for future authenticated multi-user support. Portfolio selection is currently held in application memory and must be reselected after an application restart if more than one portfolio of a type exists.

### Portfolio API

Authenticated dashboard routes are available under `/api/v1/portfolios`:

- `GET /api/v1/portfolios` and `GET /{id}/summary` — list portfolios and view equity, P&L, exposure, buying power, and risk cap.
- `POST /api/v1/portfolios` and `POST /{id}/select` — create and select a portfolio.
- `POST /{id}/deposit` and `POST /{id}/withdraw` — append audited cash movements.
- `PUT /{id}/risk-limit` — set the optional maximum open-risk cap.
- `GET /{id}/ledger`, `/positions`, and `/orders` — inspect portfolio-scoped history.

On existing PostgreSQL volumes, startup applies the additive portfolio schema bootstrap automatically when `AutoMigrateDatabase` is enabled. Back up production data before deployment and verify `/health` after the service restarts.

---

## 6. Emergency Controls & Commands

### Telegram Commands (Owner Chat Only)
> On every service startup, AgentMark automatically sends a **full dependency health notification** to your Telegram chat with one-tap **`Refresh Health`** and **`Status`** buttons, and registers `/health`, `/status`, and `/kill` in Telegram's command menu.

| Command | Action |
| :--- | :--- |
| **`/health`** | Runs a fresh check on **all 8 dependencies** (PostgreSQL, Redis, DhanHQ REST, Market Feed WS, Order Feed WS, Scrip Master, Telegram Bot API, AI config) with latencies and disconnect reasons. Includes inline **`Refresh Health`** and **`Status`** buttons. |
| **`/status`** | Replies with execution mode (`PAPER`/`LIVE`), halted state, WebSocket feed status (`Market`/`Orders`), open positions, daily P&L, consecutive losses, and India VIX regime. |
| **`/kill`** | **Emergency kill switch:** immediately halts new trading (`system:halted=true`), cancels all pending orders (in `LIVE` mode), and squares off all open positions at market. |

### HTTP Endpoints (Local / Internal)
| Endpoint | Purpose |
| :--- | :--- |
| `GET http://localhost:8080/health` | Full JSON health report for all dependencies (`?refresh=true` bypasses 30s external cache). |
| `GET http://localhost:8080/health/live` | Fast process-only liveness check. |
| `GET http://localhost:8080/health/ready` | Critical dependencies check (`postgres` + `redis`). |
| `GET http://localhost:8080/status` | Same live system snapshot as Telegram `/status`, in JSON. |
| `POST http://localhost:8080/kill` | Triggers the emergency kill switch over HTTP. |
| `POST http://localhost:8080/resume` | Clears the halt flag (`system:halted=false`) after you've investigated a `/kill` or circuit breaker. |

---

## 7. Automatic Safety Limits & Circuit Breakers

| Guardrail | Default Value | Trigger & Effect | How to Reset / Recover |
| :--- | :--- | :--- | :--- |
| **Execution Mode** | `PAPER` | No live orders sent unless explicitly set to `LIVE`. | Change `EXECUTION_MODE=LIVE` and restart. |
| **Proposal TTL** | `3 minutes` | Stale Telegram cards auto-expire. | Wait for the next fresh signal. |
| **Live Slippage Gate** | `3.0%` | Aborts approved order if LTP drifted `> 3%`. | Automatic; prevents bad fills. |
| **Symbol Cooldown** | `30 minutes` | Pauses new signals on the same underlying after a Stop-Loss or Time-Stop exit. | Clears automatically after 30 mins. |
| **Consecutive Losses** | `2 / day` | Halts new signals for the rest of the session after 2 back-to-back losing trades. | Resets automatically next trading day. |
| **Daily Drawdown Breaker** | `4.0%` of capital | Auto-triggers `/kill` halt if daily P&L hits `-4%` (e.g., `-₹8,000` on `₹2,00,000` capital). | Investigate first; resumes next day only after explicit `POST /resume`. |
| **Max Open Positions** | `1` | Blocks overlapping trades beyond the configured cap. | Wait until current position closes. |
| **Portfolio Buying Power** | Portfolio cash/equity | Blocks a trade when the selected portfolio cannot fund its required risk/exposure. | Deposit available virtual cash or close/reduce exposure. |
| **Portfolio Risk Cap** | Disabled (`0`) | When configured, blocks new risk above the portfolio-specific cap. | Lower open risk, raise the cap deliberately, or wait for positions to close. |
| **Intraday Cutoff** | `15:15 IST` | Closes all open positions before market close. | Automatic every trading day. |

---

## 8. Strike Selection Regimes & Modes

### How the Agent Picks the Option Strike
Evaluated automatically in strict priority order:

| Priority | Regime Condition | Target `\|Δ\|` Band | Expiry | Time Stop | Hard SL | T1 R:R |
| :---: | :--- | :---: | :--- | :---: | :---: | :---: |
| **1** | **Expiry Risk** (`DTE < 2` trading days) | `0.58 – 0.65` (ITM-1) | **Next Weekly** | `15 min` (`+7%`) | `-15%` | `1:1.25` |
| **2** | **VIX-Decay** (5D VIX slope `< 0`) | `0.62 – 0.70` (ITM-1/2) | Current Weekly | `15 min` (`+7%`) | `-15%` | `1:1.25` |
| **3** | **Explosive Expansion** (VIX slope `≥ 0`, `RVOL ≥ 2.2x`) | `0.48 – 0.55` (ATM) | Current Weekly | `20 min` (`+10%`) | `-18%` | `1:1.50` |
| **4** | **Standard Breakout** (VIX slope `≥ 0`, `RVOL 1.8–2.2x`) | `0.56 – 0.63` (ITM-1) | Current Weekly | `20 min` (`+8%`) | `-16%` | `1:1.50` |

Strikes with `OI < 50,000`, missing Greeks, or bid-ask spread `> 0.5%` are automatically rejected.

### `PAPER` vs. `LIVE` Mode
| Aspect | `PAPER` Mode (Default) | `LIVE` Mode |
| :--- | :--- | :--- |
| Market data, candles, OI & VIX | Real live DhanHQ feeds | Real live DhanHQ feeds |
| Telegram approval cards | Sent normally | Sent normally |
| Risk Gate & Exit Monitor | Active (simulated fills at live LTP) | Active (real DhanHQ orders & SL) |
| Real money at risk | **None** | **Yes** (real capital) |

---

## 9. Running the Backtest Tool

Use the backtest CLI to test strategy behavior over historical data before going live:

```bash
# Quick offline demo (no DhanHQ credentials required — verifies pipeline & math only)
dotnet run --project tests/TradingAgent.Backtest -c Release -- --demo --days 30

# Real DhanHQ historical replay (30–90 days)
DHAN_CLIENT_ID="<id>" DHAN_ACCESS_TOKEN="<token>" BACKTEST_FUTURES_SECURITY_ID="<fut_id>" \
  dotnet run --project tests/TradingAgent.Backtest -c Release -- --days 60
```

Read the printed go-live benchmarks (all deduct at least `₹100` per lot round-trip cost):
- **Win Rate** `>= 52%`
- **Profit Factor** `> 1.60`
- **Time-Stop Exit Ratio** `< 40%` *(if `> 45%`, consider tightening `Strategy:MinRvol` in `appsettings.json` from `1.8` to `2.2`)*

---

## 9. Checklist: Moving From Paper to Live

1. Run a real **30–90 day DhanHQ backtest** and confirm benchmarks pass.
2. Run **10 consecutive live-market sessions** in `EXECUTION_MODE=PAPER` with real Telegram approvals.
3. Verify `/kill`, `/status`, `08:40 IST` token alerts, and `15:15 IST` auto square-off all worked reliably.
4. Deploy on a static-IP VM (Azure Central India or AWS Mumbai) and whitelist the outbound IP on DhanHQ.
5. Switch `EXECUTION_MODE=LIVE` and start with **1 lot** before scaling capital.

---

## 10. Common Questions & FAQ

- **Why didn't I get any trade cards today?**  
  By design, the strategy stays flat in choppy/range-bound markets (~50–70% of NSE days). A signal only fires when TTM Squeeze, VWAP/EMA20 breakout, candle close quality, `RVOL ≥ 1.8`, active IST window, and 15-min OI unwinding *all* line up. Check `/status` to confirm the feed is `UP`, `Halted` is `False`, and `Consecutive Losses < 2`.

- **Why did an approved trade get aborted?**  
  Usually because option premium moved `> 3%` between the proposal card and your tap (`slippage`), or the 3-minute TTL expired, or you hit a cooldown/drawdown/margin limit. The edited Telegram message gives the exact reason.

- **What happens if the AI service is slow or down?**  
  After a hard 5-second timeout, the agent automatically sends the Telegram card anyway using a deterministic 3-bullet fallback (`AI Context unavailable (timeout) — Deterministic signal valid`). Your trading hot path is never blocked by the LLM.

- **What happens if the container/app restarts while a trade is open?**  
  Open positions are persisted in PostgreSQL and automatically rehydrated into `AdaptivePositionMonitor` on startup.

- **What happens when NIFTY expiry is less than 2 trading days away?**  
  The Regime Matrix Priority 1 rule automatically switches selection to the **Next Weekly** expiry to avoid 0-DTE/1-DTE theta cliff and gamma whipsaws.

---

## 11. Universal Market Engine: Market Map, Basket Management, SMC Chart & Scanner Approvals

### Market Map & Basket Management
- Open the **Market Map** tab in the Dashboard to view a responsive card grid for any basket (`repeat(auto-fill)` based on screen size) with a **Full Screen** toggle.
- Each card displays live **LTP**, **`₹` and `%` change** (red/green coded), a **mini price line chart**, a **Day Range bar** (`Low → High` with live LTP marker), Open, Prev Close, and provider source.
- **Real-time updates:** `/api/v1/market/map` fetches live batch quotes via DhanHQ REST (`POST /marketfeed/quote`), auto-subscribes equity instruments to DhanHQ WebSocket (`QuoteUpdated` SignalR push), and falls back to NSE MCP quotes when offline.
- **Manage Baskets:** Click **Manage Baskets** to:
  - Switch between predefined baskets (**NIFTY 50**, **BANK NIFTY**, **NIFTY IT**, **Configured Stock Basket**) or click **Customize** to clone a predefined basket into an editable user basket.
  - Create, rename, or delete user-defined baskets (`ume_baskets`).
  - **Add/Remove stocks with autosuggestion:** Type any stock name/symbol into the search box to get instant resolved instrument matches from Scrip Master (`/api/v1/market/symbols/search`) and add them with one click, or remove individual stocks via the `×` button on basket chips or stock cards.

### Smart Money Concepts (SMC) Chart View
- Under **Market Hub & SMC**, the **Smart Money Concepts (Model Outputs)** card supports a **Chart | Table** toggle and **Full Screen** mode, plotting intraday candle closes alongside shaded SMC zones (Order Blocks, FVGs, Sweeps, BOS/CHOCH, EQH/EQL) and dashed invalidation levels.

### Scanner Signals, Take Call & Portfolio Risk Alerts
- Scheduled market-hours scans run `LIVE_INTRADAY`, `NIFTY_OPTIONS`, `BREAKOUT_MOMENTUM`, `VWAP_PROFILE`, and `SMC_SCANNER`, logging deduplicated signals to the Signals pipeline (`strategy_signal_logs`).
- Actionable `CONFIRMED_TRADE_CANDIDATE` and top `WATCH` candidates (with valid Entry, SL, and Target1) automatically route through `ScannerSignalExecutor`:
  - Auto-executes when `AutoExecuteScannerSignals` and the active mode's auto-execute flag (`AutoExecuteInPaperMode` / `AutoExecuteInLiveMode`) are enabled.
  - Otherwise queues a **HITL trade approval** in both **Telegram** and the Dashboard **Proposals (HITL)** tab.
- From the **Scanners (12)** page, you can also click **Take Call** on any candidate row (or **Take Call (Per Setting)** / **Ask Approval (Telegram + UI)** inside the Inspect modal).
- If a trade is blocked by **Portfolio buying power**, **Risk Cap**, or **`MaxOpenPositions`**, the system surfaces an explicit alert in Telegram and records the `AbortedByRiskGate` reason in the Dashboard UI (never silently dropped).

