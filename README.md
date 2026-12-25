# AgentMark — Autonomous NSE Option Buying & HITL Trading Agent (.NET 8 + DhanHQ v2)

ASP.NET Core modular monolith implementing the master specification in [complete-system-specification---dhanhq-c-option-buying-agent.md](docs/complete-system-specification---dhanhq-c-option-buying-agent.md).

## Documentation Index

| Document | Purpose |
| :--- | :--- |
| [docs/USER_GUIDE.md](docs/USER_GUIDE.md) | **How to use the app** — daily IST workflow, reading Telegram proposal cards, `/status` & `/kill`, risk limits, regimes, paper-to-live checklist, and FAQ. |
| [docs/ENVIRONMENT_SETUP.md](docs/ENVIRONMENT_SETUP.md) | Obtaining credentials, complete env var reference, running in **every environment** (local `.NET`, backtest, Docker Compose, K8s, production VM), and troubleshooting. |
| [docs/K8S_LOCAL_DEPLOYMENT.md](docs/K8S_LOCAL_DEPLOYMENT.md) | Dedicated **Docker Desktop Kubernetes** deployment guide & Telegram webhook tunneling. |
| [docs/PROGRESS_REPORT.md](docs/PROGRESS_REPORT.md) | **Planned vs. Completed** implementation matrix against the master spec. |
| [docs/complete-system-specification---dhanhq-c-option-buying-agent.md](docs/complete-system-specification---dhanhq-c-option-buying-agent.md) | Master technical & functional specification (v1.0). |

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

## Quick Start (All Environments)

See [docs/ENVIRONMENT_SETUP.md](docs/ENVIRONMENT_SETUP.md) for full credential setup and Windows/macOS/Linux examples.

1. **Copy environment template:**
   ```bash
   cp .env.example .env
   ```

2. **Build, Test & Backtest:**
   ```bash
   dotnet build DhanTradingAgent.sln -c Release
   dotnet test DhanTradingAgent.sln -c Release
   dotnet run --project tests/TradingAgent.Backtest -c Release -- --demo --days 30
   ```

3. **Run Directly as Local `.NET` Process:**
   ```bash
   docker compose up -d postgres redis
   EXECUTION_MODE=PAPER \
     POSTGRES_CONNECTION_STRING="Host=localhost;Port=5432;Database=trading_agent;Username=trader;Password=trader_change_me" \
     REDIS_CONNECTION_STRING="localhost:6379" \
     dotnet run --project src/TradingAgent.Host --urls http://localhost:8080
   ```

4. **Run with Docker Desktop Kubernetes (Local):**
   ```powershell
   .\k8s\deploy-local.ps1   # Windows PowerShell
   ```
   ```bash
   ./k8s/deploy-local.sh    # macOS / Linux
   ```

5. **Run with Docker Compose (Full Stack):**
   ```bash
   docker compose up --build -d
   curl http://localhost:8080/health
   curl http://localhost:8080/status
   ```

## Safety Defaults
- `EXECUTION_MODE=PAPER` is the default everywhere (`appsettings.json`, `.env.example`, `Dockerfile`, `docker-compose.yml`, `k8s/configmap.yaml`).
- `POST /v2/orders` uses a **non-retrying** `HttpClient` and reconciles ambiguous failures via `GET /v2/orders/external/{correlationId}`.
- Every live execution requires Telegram inline button confirmation by `TELEGRAM_OWNER_CHAT_ID` + Redis lock + `PreTradeRiskGate` checks (`TTL`, `<= 3%` slippage, drawdown, consecutive losses, cooldown, margin).