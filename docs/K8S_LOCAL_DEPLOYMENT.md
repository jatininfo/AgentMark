# Local Deployment Guide — Docker Desktop Kubernetes

This guide deploys the full **AgentMark (`DhanTradingAgent`)** stack (`TradingAgent.Host`, PostgreSQL 16, and Redis 7) to your local **Docker Desktop Kubernetes** cluster in safe **`EXECUTION_MODE=PAPER`** mode.

---

## 1. Prerequisites

1. **Docker Desktop** installed and running.
2. **Enable Kubernetes:**
   - Open Docker Desktop → **Settings** → **Kubernetes** → check **Enable Kubernetes** → **Apply & Restart**.
3. **Verify `kubectl` context:**
   ```bash
   kubectl config use-context docker-desktop
   kubectl get nodes
   ```
   You should see `docker-desktop` with status `Ready`.
4. **Recommended Docker Desktop Resources:** at least `4 GB` RAM and `2 CPUs`.

---

## 2. Configure Secrets (Optional for Offline Smoke Test)

Real credentials are **never** committed to Git (`k8s/secret.yaml` and `.env` are gitignored).

Choose **one** option:

- **Option A — Use `.env` (simplest):**
  ```bash
  cp .env.example .env
  ```
  Edit `.env` and fill in `POSTGRES_PASSWORD` (and optionally `DHAN_CLIENT_ID`, `DHAN_ACCESS_TOKEN`, `TELEGRAM_BOT_TOKEN`, `TELEGRAM_SECRET_TOKEN`, `TELEGRAM_OWNER_CHAT_ID`, `OPENAI_OR_GEMINI_API_KEY`).

- **Option B — Use `k8s/secret.yaml`:**
  ```bash
  cp k8s/secret.example.yaml k8s/secret.yaml
  ```
  Edit `k8s/secret.yaml` with your values.

> If neither file exists, the deploy script creates a default local dev secret so PostgreSQL, Redis, and `TradingAgent.Host` still boot cleanly in offline/PAPER mode.

---

## 3. One-Command Deploy

### Windows (PowerShell)
```powershell
.\k8s\deploy-local.ps1
```

### macOS / Linux (Bash)
```bash
chmod +x k8s/deploy-local.sh
./k8s/deploy-local.sh
```

What the script does:
1. Confirms your `kubectl` context is `docker-desktop`.
2. Builds `agentmark/trading-agent:local` using the root [Dockerfile](../Dockerfile) (available immediately to Docker Desktop Kubernetes via `imagePullPolicy: IfNotPresent`).
3. Creates/updates `trading-agent-secrets` in namespace `trading-agent`.
4. Applies `k8s/` via `kubectl apply -k k8s/` (Namespace, ConfigMap, PostgreSQL StatefulSet + 2Gi PVC, Redis Deployment + 1Gi PVC, TradingAgent Deployment + `LoadBalancer` Service).
5. Waits for all rollouts to report healthy.

> **Important:** `trading-agent` runs with `replicas: 1` and `strategy: Recreate` so only one instance connects to DhanHQ WebSockets and runs `StrategyExecutionWorker`.

---

## 4. Verify Deployment

Docker Desktop Kubernetes automatically exposes `type: LoadBalancer` services on `localhost`:

```bash
kubectl get pods,svc,pvc -n trading-agent
curl http://localhost:8080/health
curl http://localhost:8080/status
```

Follow live structured JSON logs:
```bash
kubectl logs -n trading-agent -l app=trading-agent -f
```

If port `8080` is already in use on your machine, use port-forwarding instead:
```bash
kubectl port-forward -n trading-agent svc/trading-agent 18080:8080
curl http://localhost:18080/health
```

---

## 5. Testing Telegram HITL Webhook Locally

Telegram requires a public **HTTPS** URL to deliver inline button clicks (`[Approve]`, `[Half Qty]`, `[Reject]`) and `/kill` / `/status` commands.

1. Start a temporary tunnel (pick either):
   ```bash
   # Cloudflare quick tunnel (no account required)
   cloudflared tunnel --url http://localhost:8080

   # OR ngrok
   ngrok http 8080
   ```
2. Register the webhook with Telegram (replace `<BOT_TOKEN>`, `<TUNNEL_HTTPS_URL>`, and `<SECRET_TOKEN>`):
   ```bash
   curl -X POST "https://api.telegram.org/bot<BOT_TOKEN>/setWebhook" \
     -d "url=<TUNNEL_HTTPS_URL>/api/telegram/webhook" \
     -d "secret_token=<SECRET_TOKEN>"
   ```
3. Send `/status` to your bot in Telegram to verify end-to-end delivery.

---

## 6. Common Operations

| Action | Command |
| :--- | :--- |
| Rebuild & redeploy after code changes | `./k8s/deploy-local.sh` (or `.\k8s\deploy-local.ps1`) |
| Reload updated `.env` / secrets | Re-run deploy script with `--skip-build` / `-SkipBuild`, then `kubectl rollout restart deploy/trading-agent -n trading-agent` |
| Trigger emergency kill switch | `curl -X POST http://localhost:8080/kill` (or `/kill` in Telegram) |
| Resume after kill switch | `curl -X POST http://localhost:8080/resume` |
| Connect to PostgreSQL | `kubectl exec -it -n trading-agent statefulset/postgres -- psql -U trader -d trading_agent` |
| Connect to Redis | `kubectl exec -it -n trading-agent deploy/redis -- redis-cli` |
| Delete everything (keeps PVCs?) | `kubectl delete namespace trading-agent` (deletes all pods, services, secrets, and PVCs in the namespace) |

---

## 7. Moving to Cloud Production Later

Local Docker Desktop Kubernetes is ideal for verifying container health, PostgreSQL/Redis persistence, Telegram HITL approvals, and `PAPER` mode testing. Before enabling `EXECUTION_MODE=LIVE`, deploy to a static-IP VM (Azure Central India or AWS Mumbai `ap-south-1`) and whitelist the outbound IP on DhanHQ per §10.3 of the master specification.
