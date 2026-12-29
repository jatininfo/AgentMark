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
│   ├── TradingAgent.Infrastructure/  # PostgreSQL DbContext/Repositories (+ additive ume_* tables), Redis, Telegram HITL
│   ├── TradingAgent.Analytics/       # Shared TA (Skender), Volume Profile, SMC, Breadth, 52W Recovery & CentralRiskEngine
│   ├── TradingAgent.Intelligence/    # Automated RBI/SEBI RSS, NewsAPI, ECB FX/FRED Macro, classifier & sentiment engine
│   ├── TradingAgent.Scanners/        # IScanner framework, ScannerOrchestrator, 12 independent scanners & backtester
│   └── TradingAgent.Host/            # ASP.NET Core Host, /api/v1/*, SSE + SignalR MarketHub, Telegram Webhook & workers
├── web/                              # React 19 + TS + Vite + Lightweight Charts + Recharts + SignalR (11 pages, Nginx)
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

3. **Run Directly as Local `.NET` Process (+ optional Vite Dashboard dev server):**
   ```powershell
   .\run-local.ps1          # One-click: loads .env, starts Postgres/Redis, runs app
   .\run-local.ps1 -Watch   # Same with hot reload
   ```
   ```bash
   # Optional frontend hot-reload dev server (http://localhost:5173)
   cd web && npm install && npm run dev
   ```
   *(Or start `docker compose up -d postgres redis` and press **F5** in VS/Rider/VS Code — `Development` auto-loads `.env` and uses `appsettings.Development.json`.)*

4. **Run with Docker Desktop Kubernetes (Local):**
   ```powershell
   .\k8s\deploy-local.ps1   # Windows PowerShell (API :8080, Dashboard :3000)
   ```
   ```bash
   ./k8s/deploy-local.sh    # macOS / Linux (API :8080, Dashboard :3000)
   ```

5. **Run with Docker Compose (Full Stack + Web Dashboard):**
   ```bash
   docker compose up --build -d
   # Web Dashboard : http://localhost:3000
   curl http://localhost:8081/health
   curl http://localhost:8081/status
   ```

## Safety Defaults
- `EXECUTION_MODE=PAPER` is the default everywhere (`appsettings.json`, `.env.example`, `Dockerfile`, `docker-compose.yml`, `k8s/configmap.yaml`).
- `POST /v2/orders` uses a **non-retrying** `HttpClient` and reconciles ambiguous failures via `GET /v2/orders/external/{correlationId}`.
- Every live execution requires Telegram inline button confirmation by `TELEGRAM_OWNER_CHAT_ID` (or authenticated Web Dashboard HITL action) + Redis lock + `PreTradeRiskGate` checks (`TTL`, `<= 3%` slippage, drawdown, consecutive losses, cooldown, margin).
- Set `DASHBOARD_AUTH_TOKEN` in `.env` / Kubernetes Secret before exposing the dashboard beyond localhost (protects `/api/v1/*`, `/kill`, and `/resume`).