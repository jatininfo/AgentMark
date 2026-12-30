<#
.SYNOPSIS
    Builds and deploys AgentMark (DhanTradingAgent) to Docker Desktop Kubernetes in PAPER mode.
#>
param(
    [string]$ImageTag = "agentmark/trading-agent:local",
    [string]$DashboardImageTag = "agentmark/dashboard:local",
    [switch]$SkipBuild
)

$ErrorActionPreference = "Stop"
$RepoRoot = Resolve-Path (Join-Path $PSScriptRoot "..")
Set-Location $RepoRoot

Write-Host "==> Checking kubectl context..." -ForegroundColor Cyan
$Context = kubectl config current-context
if ($LASTEXITCODE -ne 0 -or [string]::IsNullOrWhiteSpace($Context)) {
    throw "kubectl is not configured. Enable Kubernetes in Docker Desktop Settings -> Kubernetes."
}
Write-Host "    Active context: $Context"
if ($Context -ne "docker-desktop") {
    Write-Warning "Active context is '$Context' (expected 'docker-desktop'). Press Ctrl+C within 5 seconds to abort."
    Start-Sleep -Seconds 5
}

if (-not $SkipBuild) {
    $BuildNumber = & (Join-Path $RepoRoot "scripts/bump-build.ps1")
    Write-Host "==> Building Docker image $ImageTag (v1.0.$BuildNumber)..." -ForegroundColor Cyan
    docker build --build-arg BUILD_NUMBER=$BuildNumber -t $ImageTag -f Dockerfile .
    if ($LASTEXITCODE -ne 0) { throw "Docker build failed for trading-agent." }
    Write-Host "==> Building Dashboard image $DashboardImageTag (v1.0.$BuildNumber)..." -ForegroundColor Cyan
    docker build --build-arg BUILD_NUMBER=$BuildNumber -t $DashboardImageTag -f web/Dockerfile ./web
    if ($LASTEXITCODE -ne 0) { throw "Docker build failed for dashboard." }
}

Write-Host "==> Ensuring namespace trading-agent exists..." -ForegroundColor Cyan
kubectl apply -f k8s/namespace.yaml

$SecretFile = Join-Path $RepoRoot "k8s/secret.yaml"
$EnvFile = Join-Path $RepoRoot ".env"

if (Test-Path $SecretFile) {
    Write-Host "==> Applying k8s/secret.yaml..." -ForegroundColor Cyan
    kubectl apply -f $SecretFile
}
elseif (Test-Path $EnvFile) {
    Write-Host "==> Creating/updating trading-agent-secrets from .env..." -ForegroundColor Cyan
    $SecretArgs = @("create", "secret", "generic", "trading-agent-secrets", "--namespace", "trading-agent", "--dry-run=client", "-o", "yaml")
    $HasPgPass = $false
    foreach ($line in Get-Content $EnvFile) {
        $trimmed = $line.Trim()
        if ([string]::IsNullOrWhiteSpace($trimmed) -or $trimmed.StartsWith("#")) { continue }
        $idx = $trimmed.IndexOf("=")
        if ($idx -lt 1) { continue }
        $k = $trimmed.Substring(0, $idx).Trim()
        $v = $trimmed.Substring($idx + 1).Trim()
        if ($k -in @("POSTGRES_PASSWORD", "DHAN_CLIENT_ID", "DHAN_ACCESS_TOKEN", "TELEGRAM_BOT_TOKEN", "TELEGRAM_SECRET_TOKEN", "TELEGRAM_OWNER_CHAT_ID", "OPENAI_OR_GEMINI_API_KEY", "DASHBOARD_AUTH_TOKEN")) {
            $SecretArgs += "--from-literal=$k=$v"
            if ($k -eq "POSTGRES_PASSWORD") { $HasPgPass = $true }
        }
    }
    if (-not $HasPgPass) {
        $SecretArgs += "--from-literal=POSTGRES_PASSWORD=change_me_local_dev"
    }
    $SecretYaml = & kubectl @SecretArgs
    $SecretYaml | kubectl apply -f -
}
else {
    Write-Warning "Neither k8s/secret.yaml nor .env found. Creating default local dev secret (PAPER/offline mode)."
    kubectl create secret generic trading-agent-secrets `
        --namespace trading-agent `
        --from-literal=POSTGRES_PASSWORD=change_me_local_dev `
        --dry-run=client -o yaml | kubectl apply -f -
}

Write-Host "==> Applying Kubernetes manifests (kustomize)..." -ForegroundColor Cyan
kubectl apply -k k8s/

Write-Host "==> Waiting for PostgreSQL, Redis, TradingAgent, and Dashboard rollouts..." -ForegroundColor Cyan
kubectl rollout status statefulset/postgres -n trading-agent --timeout=120s
kubectl rollout status deployment/redis -n trading-agent --timeout=120s
kubectl rollout status deployment/trading-agent -n trading-agent --timeout=180s
kubectl rollout status deployment/dashboard -n trading-agent --timeout=120s

Write-Host ""
Write-Host "==> Deployment complete! Current resources:" -ForegroundColor Green
kubectl get pods,svc,pvc -n trading-agent
Write-Host ""
Write-Host "Dashboard UI : http://localhost:3000" -ForegroundColor Green
Write-Host "Health check : http://localhost:8080/health" -ForegroundColor Green
Write-Host "Status check : http://localhost:8080/status" -ForegroundColor Green
Write-Host "Logs         : kubectl logs -n trading-agent -l app=trading-agent -f" -ForegroundColor Green
