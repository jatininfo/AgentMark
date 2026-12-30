#!/usr/bin/env bash
set -euo pipefail

IMAGE_TAG="${IMAGE_TAG:-agentmark/trading-agent:local}"
DASHBOARD_IMAGE_TAG="${DASHBOARD_IMAGE_TAG:-agentmark/dashboard:local}"
SKIP_BUILD="${1:-}"
SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(cd "${SCRIPT_DIR}/.." && pwd)"
cd "${REPO_ROOT}"

echo "==> Checking kubectl context..."
CONTEXT="$(kubectl config current-context)"
echo "    Active context: ${CONTEXT}"
if [[ "${CONTEXT}" != "docker-desktop" ]]; then
  echo "WARNING: Active context is '${CONTEXT}' (expected 'docker-desktop'). Press Ctrl+C within 5s to abort."
  sleep 5
fi

if [[ "${SKIP_BUILD}" != "--skip-build" ]]; then
  BUILD_NUMBER="$("${REPO_ROOT}/scripts/bump-build.sh")"
  echo "==> Building Docker image ${IMAGE_TAG} (v1.0.${BUILD_NUMBER})..."
  docker build --build-arg BUILD_NUMBER="${BUILD_NUMBER}" -t "${IMAGE_TAG}" -f Dockerfile .
  echo "==> Building Dashboard image ${DASHBOARD_IMAGE_TAG} (v1.0.${BUILD_NUMBER})..."
  docker build --build-arg BUILD_NUMBER="${BUILD_NUMBER}" -t "${DASHBOARD_IMAGE_TAG}" -f web/Dockerfile ./web
fi

echo "==> Ensuring namespace trading-agent exists..."
kubectl apply -f k8s/namespace.yaml

if [[ -f k8s/secret.yaml ]]; then
  echo "==> Applying k8s/secret.yaml..."
  kubectl apply -f k8s/secret.yaml
elif [[ -f .env ]]; then
  echo "==> Creating/updating trading-agent-secrets from .env..."
  ARGS=()
  HAS_PG_PASS=0
  while IFS= read -r line || [[ -n "$line" ]]; do
    line="${line%%$'\r'}"
    [[ -z "$line" || "$line" == \#* ]] && continue
    key="${line%%=*}"
    val="${line#*=}"
    case "$key" in
      POSTGRES_PASSWORD|DHAN_CLIENT_ID|DHAN_ACCESS_TOKEN|TELEGRAM_BOT_TOKEN|TELEGRAM_SECRET_TOKEN|TELEGRAM_OWNER_CHAT_ID|OPENAI_OR_GEMINI_API_KEY|DASHBOARD_AUTH_TOKEN)
        ARGS+=("--from-literal=${key}=${val}")
        [[ "$key" == "POSTGRES_PASSWORD" ]] && HAS_PG_PASS=1
        ;;
    esac
  done < .env
  [[ $HAS_PG_PASS -eq 0 ]] && ARGS+=("--from-literal=POSTGRES_PASSWORD=change_me_local_dev")
  kubectl create secret generic trading-agent-secrets \
    --namespace trading-agent \
    "${ARGS[@]}" \
    --dry-run=client -o yaml | kubectl apply -f -
else
  echo "WARNING: Neither k8s/secret.yaml nor .env found. Creating local dev secret (PAPER/offline mode)."
  kubectl create secret generic trading-agent-secrets \
    --namespace trading-agent \
    --from-literal=POSTGRES_PASSWORD=change_me_local_dev \
    --dry-run=client -o yaml | kubectl apply -f -
fi

echo "==> Applying Kubernetes manifests (kustomize)..."
kubectl apply -k k8s/

echo "==> Waiting for rollouts..."
kubectl rollout status statefulset/postgres -n trading-agent --timeout=120s
kubectl rollout status deployment/redis -n trading-agent --timeout=120s
kubectl rollout status deployment/trading-agent -n trading-agent --timeout=180s
kubectl rollout status deployment/dashboard -n trading-agent --timeout=120s

echo ""
echo "==> Deployment complete!"
kubectl get pods,svc,pvc -n trading-agent
echo ""
echo "Dashboard UI : http://localhost:3000"
echo "Health check : http://localhost:8080/health"
echo "Status check : http://localhost:8080/status"
echo "Logs         : kubectl logs -n trading-agent -l app=trading-agent -f"
