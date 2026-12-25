# AgentMark — Autonomous NSE Option Buying & HITL Trading Agent (.NET 8 + DhanHQ v2)

ASP.NET Core modular monolith implementing the master specification in [complete-system-specification---dhanhq-c-option-buying-agent.md](docs/complete-system-specification---dhanhq-c-option-buying-agent.md).

See [docs/PROGRESS_REPORT.md](docs/PROGRESS_REPORT.md) for the complete **Planned vs. Completed** tracking report against every requirement section.

## Architecture

```text
DhanTradingAgent.sln
├── src/
│   ├── TradingAgent.Domain/          # Pure records, enums, options, interfaces (zero external deps)
│   ├── TradingAgent.DhanClient/      # DhanHQ v2 REST client, Binary WebSocket decoder, ScripMaster, RateLimiters
│   ├── TradingAgent.MarketData/      # Channel<Tick> pipeline, 1m/5m CandleAggregator, RingBuffers, OI store, VIX provider
│   ├── TradingAgent.Strategies/      # VSqueezeOptionStrategy (Skender), EntryWindowFilter, IndicatorCalculator
│   ├── TradingAgent.Agent/           # Microsoft Semantic Kernel + read-only plugins + 5s timeout/fallback
│   ├── TradingAgent.Execution/       # DynamicStrikeSelector, PositionSizing, PreTradeRiskGate, AdaptivePositionMonitor,
│   │                                 # PaperExecutionAdapter, DhanLiveExecutionAdapter, ProposalOrchestrator, KillSwitch
│   ├── TradingAgent.Infrastructure/  # PostgreSQL DbContext/Repositories, RedisStateService, TelegramHitlService, Sweeper
│   └── TradingAgent.Host/            # ASP.NET Core Host, Telegram Webhook, /kill, /status, /health, scheduled workers
└── tests/
    ├── TradingAgent.UnitTests/       # xUnit test suite covering hot path, strategy, strikes, risk gate, parsing & AI fallback
    └── TradingAgent.Backtest/        # Historical 5m Futures + Rolling Option replay CLI (with --demo mode)
```

## Quick Start

1. **Copy environment template:**
   ```bash
   cp .env.example .env
   ```
   Fill in `DHAN_CLIENT_ID`, `DHAN_ACCESS_TOKEN`, `TELEGRAM_BOT_TOKEN`, `TELEGRAM_SECRET_TOKEN`, `TELEGRAM_OWNER_CHAT_ID`, and `OPENAI_OR_GEMINI_API_KEY`. `EXECUTION_MODE` defaults to `PAPER`.

2. **Build & Test locally:**
   ```bash
   dotnet build DhanTradingAgent.sln -c Release
   dotnet test DhanTradingAgent.sln -c Release
   ```

3. **Run Backtest Harness:**
   ```bash
   # Offline synthetic replay smoke test:
   dotnet run --project tests/TradingAgent.Backtest -c Release -- --demo --days 30

   # Live DhanHQ historical replay:
   DHAN_CLIENT_ID=... DHAN_ACCESS_TOKEN=... BACKTEST_FUTURES_SECURITY_ID=... \
     dotnet run --project tests/TradingAgent.Backtest -c Release -- --days 60
   ```

4. **Run with Docker Desktop Kubernetes (Local):**
   See [docs/K8S_LOCAL_DEPLOYMENT.md](docs/K8S_LOCAL_DEPLOYMENT.md).
   ```powershell
   # Windows PowerShell
   .\k8s\deploy-local.ps1
   ```
   ```bash
   # macOS / Linux
   ./k8s/deploy-local.sh
   ```

5. **Run with Docker Compose (PostgreSQL 16 + Redis 7 + Host):**
   ```bash
   docker compose up --build -d
   curl http://localhost:8080/health
   curl http://localhost:8080/status
   ```

## Safety Defaults
- `EXECUTION_MODE=PAPER` is the default everywhere (`appsettings.json`, `.env.example`, `Dockerfile`, `docker-compose.yml`).
- `POST /v2/orders` uses a **non-retrying** `HttpClient` and reconciles ambiguous failures via `GET /v2/orders/external/{correlationId}`.
- Every live execution requires Telegram inline button confirmation by `TELEGRAM_OWNER_CHAT_ID` + Redis lock + `PreTradeRiskGate` checks (`TTL`, `<= 3%` slippage, drawdown, consecutive losses, cooldown, margin).