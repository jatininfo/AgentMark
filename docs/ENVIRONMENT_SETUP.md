# Environment Setup & Multi-Environment Run Guide

Complete guide for configuring credentials, understanding all settings, and running **AgentMark (`DhanTradingAgent`)** across every supported environment:

1. [Prerequisites](#1-prerequisites)
2. [Obtaining Required Credentials](#2-obtaining-required-credentials)
3. [Environment Variable & Configuration Reference](#3-environment-variable--configuration-reference)
4. [Environment 1 — Local `.NET` Process (Development)](#4-environment-1--local-net-process-development)
5. [Environment 2 — Unit Tests & Backtest Harness](#5-environment-2--unit-tests--backtest-harness)
6. [Environment 3 — Docker Compose (Local Full Stack)](#6-environment-3--docker-compose-local-full-stack)
7. [Environment 4 — Docker Desktop Kubernetes (Local)](#7-environment-4--docker-desktop-kubernetes-local)
8. [Environment 5 — Production Cloud VM (Azure Central India / AWS Mumbai)](#8-environment-5--production-cloud-vm-azure-central-india--aws-mumbai)
9. [HTTP Endpoints & Telegram Commands](#9-http-endpoints--telegram-commands)
10. [Troubleshooting](#10-troubleshooting)

---

## 1. Prerequisites

| Tool | Local `.NET` | Backtest `--demo` | Docker Compose | Docker Desktop K8s | Prod Cloud VM |
| :--- | :---: | :---: | :---: | :---: | :---: |
| **.NET 8 SDK** (`8.0.x`) | Required | Required | Optional | Optional | Optional |
| **PostgreSQL 16** | Required* | Not needed | Included | Included | Included |
| **Redis 7** | Required* | Not needed | Included | Included | Included |
| **Docker Desktop / Engine** | Recommended* | Not needed | Required | Required | Required |
| **`kubectl`** | Not needed | Not needed | Not needed | Required | Optional |
| **`cloudflared` or `ngrok`** | For Telegram HITL | Not needed | For Telegram HITL | For Telegram HITL | Not needed (use domain + TLS) |

*\*Easiest option locally: start only PostgreSQL & Redis using `docker compose up -d postgres redis`.*

Verify local toolchain:
```bash
dotnet --list-sdks
docker --version
docker compose version
kubectl version --client   # only for Kubernetes
```

---

## 2. Obtaining Required Credentials

> **Security Rule:** Never commit `.env`, `k8s/secret.yaml`, or real API tokens to Git. Both files are already listed in `.gitignore`.

### 2.1 DhanHQ v2 Credentials (`DHAN_CLIENT_ID`, `DHAN_ACCESS_TOKEN`)
1. Log in to [web.dhan.co](https://web.dhan.co) → **Profile** → **DhanHQ Trading & Data APIs**.
2. Copy your numeric **Client ID** (`DHAN_CLIENT_ID`).
3. Ensure **Data API** subscription is active (required for Option Chain, Live Market Feed, Historical Charts, and Rolling Options).
4. Generate a daily **Access Token** (`DHAN_ACCESS_TOKEN`).
   - Note: DhanHQ tokens expire daily; the agent runs an automated health check at **`08:40 IST`** (`GET /v2/profile`) and sends an urgent Telegram alert if the token is expired.
5. For **`EXECUTION_MODE=LIVE`**, whitelist your VM's **static outbound IP** under Static IP settings on DhanHQ.

### 2.2 Telegram HITL Bot (`TELEGRAM_BOT_TOKEN`, `TELEGRAM_OWNER_CHAT_ID`, `TELEGRAM_SECRET_TOKEN`)
1. Open Telegram and message **`@BotFather`** → send `/newbot` → follow prompts → copy the bot token (`TELEGRAM_BOT_TOKEN`).
2. Start a chat with your new bot (send `hi`), then retrieve your numeric **Chat ID** (`TELEGRAM_OWNER_CHAT_ID`) by calling:
   ```bash
   curl "https://api.telegram.org/bot<TELEGRAM_BOT_TOKEN>/getUpdates"
   ```
   Look for `result[0].message.chat.id`. Only requests matching this exact user/chat ID are accepted; all other traffic is dropped silently.
3. Generate a random webhook secret (`TELEGRAM_SECRET_TOKEN`, alphanumeric/underscore/hyphen):
   ```bash
   # macOS / Linux
   openssl rand -hex 24

   # Windows PowerShell
   [guid]::NewGuid().ToString("N") + [guid]::NewGuid().ToString("N")
   ```
4. Register the webhook (requires a public **HTTPS** URL — use `cloudflared`/`ngrok` locally, or your domain in production):
   ```bash
   curl -X POST "https://api.telegram.org/bot<TELEGRAM_BOT_TOKEN>/setWebhook" \
     -d "url=<PUBLIC_HTTPS_URL>/api/telegram/webhook" \
     -d "secret_token=<TELEGRAM_SECRET_TOKEN>"
   ```

### 2.3 AI Enrichment Key (`OPENAI_OR_GEMINI_API_KEY`, `AI_PROVIDER`, `AI_MODEL_ID`, `AI_ENDPOINT`)
Semantic Kernel is optional at startup — if `OPENAI_OR_GEMINI_API_KEY` is empty, the agent runs with deterministic fallback rationale (`UsedFallback: true`).

- **OpenAI:**
  ```env
  AI_PROVIDER=OpenAI
  AI_MODEL_ID=gpt-4o-mini
  OPENAI_OR_GEMINI_API_KEY=sk-...
  # leave AI_ENDPOINT unset
  ```
- **Google Gemini (OpenAI-compatible endpoint):**
  ```env
  AI_PROVIDER=OpenAI
  AI_MODEL_ID=gemini-2.0-flash
  AI_ENDPOINT=https://generativelanguage.googleapis.com/v1beta/openai/
  OPENAI_OR_GEMINI_API_KEY=AIza...
  ```
- **Azure OpenAI:**
  ```env
  AI_PROVIDER=AzureOpenAI
  AI_MODEL_ID=<your-deployment-name>
  AI_ENDPOINT=https://<resource>.openai.azure.com/
  OPENAI_OR_GEMINI_API_KEY=<azure-key>
  ```

---

## 3. Environment Variable & Configuration Reference

Mapped in [Program.cs](../src/TradingAgent.Host/Program.cs) (`ApplyEnvOverrides`) on top of [appsettings.json](../src/TradingAgent.Host/appsettings.json). Template: [.env.example](../.env.example).

| Environment Variable | Config Path (`appsettings.json`) | Default | Required | Notes |
| :--- | :--- | :--- | :---: | :--- |
| `EXECUTION_MODE` | `Trading:ExecutionMode` | `PAPER` | No | `PAPER` or `LIVE`. **Always start in `PAPER`.** |
| `CAPITAL_INR` | `Risk:CapitalInr` | `200000` | No | Base capital used for sizing and daily drawdown limit. |
| `MAX_RISK_PER_TRADE_PCT` | `Risk:MaxRiskPerTradePct` | `0.015` | No | `1.5%` max risk per trade. |
| `MAX_DAILY_DRAWDOWN_PCT` | `Risk:MaxDailyDrawdownPct` | `0.04` | No | `4.0%` daily loss triggers automatic `/kill` halt. |
| `MAX_SLIPPAGE_PCT` | `Risk:MaxSlippagePct` | `0.03` | No | `3.0%` max drift between proposal price and live LTP. |
| `MAX_OPEN_POSITIONS` | `Risk:MaxOpenPositions` | `1` | No | Hard cap on concurrent open positions. |
| `PROPOSAL_TTL_SECONDS` | `Trading:ProposalTtlSeconds` | `180` | No | Telegram approval window (3 minutes). |
| `DHAN_CLIENT_ID` | `Dhan:ClientId` | `""` | For live feed/orders | Numeric Dhan client ID. |
| `DHAN_ACCESS_TOKEN` | `Dhan:AccessToken` | `""` | For live feed/orders | Daily JWT access token (if blank, WS workers idle safely). |
| `TELEGRAM_BOT_TOKEN` | `Telegram:BotToken` | `""` | For HITL | From `@BotFather`. If blank, cards log to stdout. |
| `TELEGRAM_SECRET_TOKEN` | `Telegram:SecretToken` | `""` | Recommended | Checked via `X-Telegram-Bot-Api-Secret-Token` header. |
| `TELEGRAM_OWNER_CHAT_ID` | `Telegram:OwnerChatId` | `0` | For HITL | Only this numeric ID can approve/reject or run `/kill`/`/status`. |
| `OPENAI_OR_GEMINI_API_KEY` | `Ai:ApiKey` | `""` | Optional | If blank, deterministic fallback rationale is used. |
| `AI_PROVIDER` | `Ai:Provider` | `OpenAI` | No | `OpenAI` or `AzureOpenAI`. |
| `AI_MODEL_ID` | `Ai:ModelId` | `gpt-4o-mini` | No | Model or Azure deployment name. |
| `AI_ENDPOINT` | `Ai:Endpoint` | `null` | Conditional | Required for Azure OpenAI or Gemini OpenAI-compat URL. |
| `POSTGRES_CONNECTION_STRING` | `Infrastructure:PostgresConnectionString` | `Host=postgres;...` | Yes | Use `Host=localhost;Port=5432;...` when running `.NET` directly. |
| `REDIS_CONNECTION_STRING` | `Infrastructure:RedisConnectionString` | `redis:6379` | Yes | Use `localhost:6379` when running `.NET` directly. |
| `POSTGRES_PASSWORD` | *(Compose / K8s only)* | `trader_change_me` | Compose/K8s | Sets password on the PostgreSQL container. |
| `BACKTEST_FUTURES_SECURITY_ID` | *(Backtest CLI only)* | `""` | Live backtest | Current-month `NIFTY FUT` `securityId` from Scrip Master. |
| `ASPNETCORE_URLS` | *(ASP.NET Core)* | `http://+:8080` (Docker) / `:5000` (`dotnet run`) | No | Set to `http://localhost:8080` for consistency. |
| `TZ` | *(OS / Container)* | `Asia/Kolkata` (Docker/K8s) | No | IST timezone for logs/containers (domain math uses explicit `IstTime`). |
| `OTEL_EXPORTER_OTLP_ENDPOINT` | *(OpenTelemetry)* | unset | Optional | OTLP collector URL (e.g., Jaeger / Grafana Tempo). |

Additional strategy tuning knobs (`BollingerPeriod`, `MinRvol`, `LowVixThreshold`, `HighVixThreshold`, `UseStopLossLimitOnOptions`, `StopLossLimitBufferPct`, `AllowOneLotFloorOverride`, `EnableStockBasket`, etc.) live in [appsettings.json](../src/TradingAgent.Host/appsettings.json).

---

## 4. Environment 1 — Local `.NET` Process (Development)

Best for debugging, stepping through code in VS / VS Code / Rider, and fast iteration with hot reload.

### Step 1: Start PostgreSQL & Redis
```bash
docker compose up -d postgres redis
```
*(Exposes PostgreSQL on `localhost:5432` with password `trader_change_me`, and Redis on `localhost:6379`.)*

### Step 2: Set Environment Variables & Run

> **Note:** [appsettings.json](../src/TradingAgent.Host/appsettings.json) defaults to Docker hostnames (`postgres`, `redis`), so always override them to `localhost` when running directly on your host machine.

**Windows (PowerShell):**
```powershell
$env:EXECUTION_MODE = "PAPER"
$env:POSTGRES_CONNECTION_STRING = "Host=localhost;Port=5432;Database=trading_agent;Username=trader;Password=trader_change_me"
$env:REDIS_CONNECTION_STRING = "localhost:6379"

# Optional — uncomment when testing DhanHQ / Telegram / AI:
# $env:DHAN_CLIENT_ID = "your_client_id"
# $env:DHAN_ACCESS_TOKEN = "your_daily_token"
# $env:TELEGRAM_BOT_TOKEN = "your_bot_token"
# $env:TELEGRAM_SECRET_TOKEN = "your_webhook_secret"
# $env:TELEGRAM_OWNER_CHAT_ID = "123456789"
# $env:OPENAI_OR_GEMINI_API_KEY = "your_llm_key"

dotnet run --project src/TradingAgent.Host --urls http://localhost:8080
```

**macOS / Linux (Bash):**
```bash
export EXECUTION_MODE=PAPER
export POSTGRES_CONNECTION_STRING="Host=localhost;Port=5432;Database=trading_agent;Username=trader;Password=trader_change_me"
export REDIS_CONNECTION_STRING="localhost:6379"

# Optional:
# export DHAN_CLIENT_ID="your_client_id"
# export DHAN_ACCESS_TOKEN="your_daily_token"
# export TELEGRAM_BOT_TOKEN="your_bot_token"
# export TELEGRAM_SECRET_TOKEN="your_webhook_secret"
# export TELEGRAM_OWNER_CHAT_ID="123456789"
# export OPENAI_OR_GEMINI_API_KEY="your_llm_key"

dotnet run --project src/TradingAgent.Host --urls http://localhost:8080
```

For hot reload during development:
```bash
dotnet watch run --project src/TradingAgent.Host --urls http://localhost:8080
```

### Step 3: Verify
```bash
curl http://localhost:8080/health
curl http://localhost:8080/status
```

### Optional: Persisting Local Dev Secrets via `dotnet user-secrets`
Instead of exporting env vars in every terminal:
```bash
cd src/TradingAgent.Host
dotnet user-secrets init
dotnet user-secrets set "Infrastructure:PostgresConnectionString" "Host=localhost;Port=5432;Database=trading_agent;Username=trader;Password=trader_change_me"
dotnet user-secrets set "Infrastructure:RedisConnectionString" "localhost:6379"
dotnet user-secrets set "Dhan:ClientId" "your_client_id"
dotnet user-secrets set "Dhan:AccessToken" "your_daily_token"
```

---

## 5. Environment 2 — Unit Tests & Backtest Harness

No PostgreSQL, Redis, or Docker containers are required.

```bash
# Build full solution
dotnet build DhanTradingAgent.sln -c Release

# Run unit tests (30 tests covering decoder, candles, OI, strategy, strike selector, risk gate, AI fallback)
dotnet test DhanTradingAgent.sln -c Release

# Offline synthetic backtest smoke run
dotnet run --project tests/TradingAgent.Backtest -c Release -- --demo --days 30

# Live DhanHQ 60-day historical replay (requires active Data API token & Futures securityId)
DHAN_CLIENT_ID="<id>" DHAN_ACCESS_TOKEN="<token>" BACKTEST_FUTURES_SECURITY_ID="<fut_id>" \
  dotnet run --project tests/TradingAgent.Backtest -c Release -- --days 60
```

**Go-Live Acceptance Benchmarks (§9 of master spec):**
- Profit Factor `> 1.6`
- Win Rate `>= 52%`
- Time-Stop Exit Ratio `< 40%`
- Minimum `₹100` per lot round-trip transaction cost deducted.

---

## 6. Environment 3 — Docker Compose (Local Full Stack)

Runs PostgreSQL 16, Redis 7, and `TradingAgent.Host` together in containers.

```bash
# 1. Create .env from template and fill in values
cp .env.example .env

# 2. Build and start in background
docker compose up --build -d

# 3. Check container health & logs
docker compose ps
docker compose logs -f trading-agent

# 4. Verify endpoints
curl http://localhost:8080/health
curl http://localhost:8080/status

# 5. Rebuild after code changes
docker compose up --build -d trading-agent

# 6. Stop stack (keeps Postgres/Redis volumes)
docker compose down

# 7. Stop stack and wipe all local data volumes
docker compose down -v
```

---

## 7. Environment 4 — Docker Desktop Kubernetes (Local)

Full step-by-step instructions (including secrets, Telegram HTTPS webhook tunneling, and ops commands) are in [docs/K8S_LOCAL_DEPLOYMENT.md](K8S_LOCAL_DEPLOYMENT.md).

Quick start:
1. Enable Kubernetes in **Docker Desktop → Settings → Kubernetes**.
2. Optionally create `.env` (from `.env.example`) or `k8s/secret.yaml` (from `k8s/secret.example.yaml`).
3. Deploy:
   ```powershell
   # Windows PowerShell
   .\k8s\deploy-local.ps1
   ```
   ```bash
   # macOS / Linux
   ./k8s/deploy-local.sh
   ```
4. Verify:
   ```bash
   kubectl get pods,svc,pvc -n trading-agent
   curl http://localhost:8080/health
   curl http://localhost:8080/status
   ```

---

## 8. Environment 5 — Production Cloud VM (Azure Central India / AWS Mumbai)

Per §2 & §10.3 of the master spec, live order execution requires a **dedicated static outbound IP** in India (`ap-south-1` / Azure Central India) whitelisted on DhanHQ.

### Step 1: Provision VM & Firewall
- **OS:** Ubuntu 24.04 LTS (2 vCPU, 4 GB RAM minimum).
- **Network:** Attach a static public IP (AWS Elastic IP / Azure Static Public IP).
- **Security Group / NSG:**
  - Allow outbound HTTPS/WSS (`443`).
  - Allow inbound `443` (TLS reverse proxy for `/api/telegram/webhook` only).
  - Restrict inbound `22` (SSH) to your IP.
  - Do **not** expose `5432`, `6379`, or `8080` publicly.

### Step 2: Install Docker & Configure Secrets
```bash
sudo apt-get update && sudo apt-get install -y docker.io docker-compose-plugin caddy
git clone https://github.com/jatininfo/AgentMark.git && cd AgentMark
cp .env.example .env
chmod 600 .env
# Edit .env with strong POSTGRES_PASSWORD, real Dhan/Telegram/AI credentials
# Keep EXECUTION_MODE=PAPER initially!
```

### Step 3: Put HTTPS in Front of `/api/telegram/webhook` (Caddy Example)
Configure `/etc/caddy/Caddyfile` (auto-provisions Let's Encrypt TLS):
```caddyfile
trading.yourdomain.com {
    handle /api/telegram/webhook {
        reverse_proxy 127.0.0.1:8080
    }
    respond 403
}
```
Reload Caddy (`sudo systemctl reload caddy`) and register the Telegram webhook pointing to `https://trading.yourdomain.com/api/telegram/webhook`.

### Step 4: Start Stack & Run 10-Day Paper Validation
```bash
docker compose up --build -d
curl -s http://localhost:8080/status
```
- Confirm `EXECUTION_MODE=PAPER`, `MarketFeedConnected=true`, `OrderFeedConnected=true`.
- Whitelist the VM's static public IP on DhanHQ.
- Test `/status` and `/kill` commands in Telegram (then `POST http://localhost:8080/resume`).
- Run **10 consecutive live-market sessions** in `PAPER` mode with real Telegram approvals.

### Step 5: Promote to Live (1 Lot First)
Only after passing backtest benchmarks and 10 consecutive clean `PAPER` sessions:
1. Update `.env`: set `EXECUTION_MODE=LIVE` (start with conservative `CAPITAL_INR` / 1 lot).
2. Restart: `docker compose up -d trading-agent`.
3. Verify daily `08:40 IST` Telegram token health message before `09:15 IST` market open.

### Production & SEBI Compliance Checklist
- [ ] Static outbound IP whitelisted on DhanHQ.
- [ ] Default-safe `EXECUTION_MODE=PAPER` verified on container startup.
- [ ] Strong unique `POSTGRES_PASSWORD` and `TELEGRAM_SECRET_TOKEN` configured.
- [ ] Daily `08:40 IST` token health check + Telegram alert verified.
- [ ] Hard `/kill` switch tested end-to-end in `PAPER` mode.
- [ ] API call rates & retail algo execution aligned with DhanHQ policies and current SEBI guidelines.

---

## 9. HTTP Endpoints & Telegram Commands

| Endpoint / Command | Method / Source | Purpose |
| :--- | :--- | :--- |
| `/health` | `GET` | Liveness/readiness health check (`{ "status": "healthy", "utc": ... }`). |
| `/status` | `GET` | JSON snapshot of execution mode, halt state, feed connectivity, open positions, daily P&L, VIX regime. |
| `/kill` | `POST` | Emergency kill switch: sets `system:halted=true`, cancels pending live orders, squares off open positions. |
| `/resume` | `POST` | Clears `system:halted=false` in Redis. |
| `/api/telegram/webhook` | `POST` | Secured Telegram webhook (`X-Telegram-Bot-Api-Secret-Token` + `TELEGRAM_OWNER_CHAT_ID`). |
| `/status` | Telegram | Sends formatted status summary to owner chat. |
| `/kill` | Telegram | Triggers emergency kill switch from Telegram. |

---

## 10. Troubleshooting

| Symptom | Cause | Fix |
| :--- | :--- | :--- |
| `Npgsql` fails resolving host `postgres` locally | Using container hostname from `appsettings.json` | Set `POSTGRES_CONNECTION_STRING` to `Host=localhost;Port=5432;...` |
| `Npgsql` password authentication failed locally | `appsettings.json` uses `trader`, `docker-compose.yml` defaults to `trader_change_me` | Match `Password=...` with your `POSTGRES_PASSWORD` |
| Redis connection errors locally | Using `redis:6379` instead of `localhost:6379` | Set `REDIS_CONNECTION_STRING=localhost:6379` and confirm Redis container is running |
| Port `8080` already in use | Another local service binds `8080` | Use `--urls http://localhost:18080` (`dotnet run`) or `kubectl port-forward -n trading-agent svc/trading-agent 18080:8080` |
| `DhanMarketFeedWorker running in idle mode` | `DHAN_CLIENT_ID` or `DHAN_ACCESS_TOKEN` is blank | Expected for offline smoke tests; supply both credentials for live feeds |
| Telegram buttons do nothing | Missing HTTPS webhook, wrong `TELEGRAM_SECRET_TOKEN`, or mismatched `TELEGRAM_OWNER_CHAT_ID` | Verify via `curl "https://api.telegram.org/bot<TOKEN>/getWebhookInfo"` |
| `k8s` deploy warns about context | `kubectl` not pointing at `docker-desktop` | Run `kubectl config use-context docker-desktop` |
| `08:40 IST` urgent token alert | DhanHQ daily JWT token expired | Generate a new token on DhanHQ, update `.env` / K8s secret, and restart `trading-agent` |
