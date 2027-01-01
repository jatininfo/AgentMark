cd D:\Source\Repos\AgentMark
git fetch
git pull
$BuildNumber = & (Join-Path $PSScriptRoot "scripts/bump-build.ps1")
$env:BUILD_NUMBER = "$BuildNumber"
Write-Host "==> Building AgentMark v1.0.$BuildNumber (Build #$BuildNumber)..." -ForegroundColor Cyan
docker build --build-arg BUILD_NUMBER=$BuildNumber -t agentmark/trading-agent:local -f Dockerfile .
docker build --build-arg BUILD_NUMBER=$BuildNumber -t agentmark/dashboard:local -f web/Dockerfile ./web
docker compose up -d --build --force-recreate --remove-orphans postgres redis trading-agent dashboard
