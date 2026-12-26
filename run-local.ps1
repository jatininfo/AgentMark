<#
.SYNOPSIS
    One-click local development launcher for AgentMark (DhanTradingAgent).
    Loads .env from repo root, starts PostgreSQL & Redis via Docker Compose,
    auto-maps container hostnames to local ports, and runs TradingAgent.Host.

.EXAMPLE
    .\run-local.ps1
    .\run-local.ps1 -Watch
    .\run-local.ps1 -SkipInfra -Url http://localhost:5189
#>
param(
    [switch]$Watch,
    [switch]$SkipInfra,
    [string]$Url = "http://localhost:8080",
    [string]$EnvFile = ""
)

$ErrorActionPreference = "Stop"
$RepoRoot = $PSScriptRoot
Set-Location $RepoRoot

if ([string]::IsNullOrWhiteSpace($EnvFile)) {
    $EnvFile = Join-Path $RepoRoot ".env"
}

Write-Host "=== AgentMark Local Development Launcher ===" -ForegroundColor Cyan

# 1. Load .env into current process only (never mutates user/system env or .env on disk).
$LoadedCount = 0
if (Test-Path $EnvFile) {
    Write-Host "==> Loading configuration from $EnvFile" -ForegroundColor Cyan
    foreach ($rawLine in Get-Content $EnvFile) {
        $line = $rawLine.Trim()
        if ([string]::IsNullOrWhiteSpace($line) -or $line.StartsWith("#")) { continue }
        if ($line.StartsWith("export ")) { $line = $line.Substring(7).TrimStart() }

        $eqIdx = $line.IndexOf("=")
        if ($eqIdx -lt 1) { continue }

        $key = $line.Substring(0, $eqIdx).Trim()
        $val = $line.Substring($eqIdx + 1).Trim()

        # Strip matching surrounding quotes or trailing unquoted inline comment.
        if (($val.Length -ge 2) -and (($val.StartsWith('"') -and $val.EndsWith('"')) -or ($val.StartsWith("'") -and $val.EndsWith("'")))) {
            $val = $val.Substring(1, $val.Length - 2)
        }
        else {
            $commentMatch = [regex]::Match($val, '\s+#')
            if ($commentMatch.Success) {
                $val = $val.Substring(0, $commentMatch.Index).TrimEnd()
            }
        }

        [Environment]::SetEnvironmentVariable($key, $val, "Process")
        $LoadedCount++
    }
    Write-Host "    Loaded $LoadedCount variable(s) from .env"
}
else {
    Write-Warning ".env not found at $EnvFile. Running with defaults (PAPER mode). Copy .env.example -> .env to add credentials."
}

# 2. Ensure Development environment & safe defaults.
$env:ASPNETCORE_ENVIRONMENT = "Development"
if ([string]::IsNullOrWhiteSpace($env:EXECUTION_MODE)) {
    $env:EXECUTION_MODE = "PAPER"
}

# Auto-map Docker Compose hostnames to local forwarded ports from docker-compose.yml (Postgres: 5432, Redis: 16379).
if ([string]::IsNullOrWhiteSpace($env:POSTGRES_CONNECTION_STRING) -or $env:POSTGRES_CONNECTION_STRING -match "(?i)Host=postgres(;|$)") {
    $env:POSTGRES_CONNECTION_STRING = "Host=localhost;Port=5432;Database=trading_agent;Username=trader;Password=trader"
    Write-Host "    Mapped POSTGRES_CONNECTION_STRING -> localhost:5432 (docker-compose)" -ForegroundColor DarkGray
}
if ([string]::IsNullOrWhiteSpace($env:REDIS_CONNECTION_STRING) -or $env:REDIS_CONNECTION_STRING -match "(?i)^redis(:6379)?$") {
    $env:REDIS_CONNECTION_STRING = "localhost:16379"
    Write-Host "    Mapped REDIS_CONNECTION_STRING    -> localhost:16379 (docker-compose)" -ForegroundColor DarkGray
}

# 3. Print masked configuration summary (never prints secrets).
function Get-MaskedState([string]$value) {
    if ([string]::IsNullOrWhiteSpace($value)) { return "NOT SET" }
    return "SET (len=$($value.Length))"
}

Write-Host ""
Write-Host "    EXECUTION_MODE      : $($env:EXECUTION_MODE)" -ForegroundColor $(if ($env:EXECUTION_MODE -eq "LIVE") { "Red" } else { "Green" })
Write-Host "    DHAN_CLIENT_ID      : $(Get-MaskedState $env:DHAN_CLIENT_ID)"
Write-Host "    DHAN_ACCESS_TOKEN   : $(Get-MaskedState $env:DHAN_ACCESS_TOKEN)"
Write-Host "    TELEGRAM_BOT_TOKEN  : $(Get-MaskedState $env:TELEGRAM_BOT_TOKEN)"
Write-Host "    TELEGRAM_CHAT_ID    : $(Get-MaskedState $env:TELEGRAM_OWNER_CHAT_ID)"
Write-Host "    AI_API_KEY          : $(Get-MaskedState $env:OPENAI_OR_GEMINI_API_KEY)"
Write-Host "    POSTGRES            : $($env:POSTGRES_CONNECTION_STRING -replace 'Password=[^;]*', 'Password=***')"
Write-Host "    REDIS               : $($env:REDIS_CONNECTION_STRING)"
Write-Host "    URL                 : $Url"
Write-Host ""

if ($env:EXECUTION_MODE -eq "LIVE") {
    Write-Warning "EXECUTION_MODE is LIVE! Real orders may be placed upon Telegram approval."
    Start-Sleep -Seconds 3
}

# 4. Start PostgreSQL & Redis via Docker Compose unless -SkipInfra is specified.
if (-not $SkipInfra) {
    Write-Host "==> Starting PostgreSQL & Redis containers..." -ForegroundColor Cyan
    docker compose up -d postgres redis
    if ($LASTEXITCODE -ne 0) {
        throw "Failed to start postgres/redis via docker compose. Is Docker Desktop running? (Or re-run with -SkipInfra)"
    }

    foreach ($svc in @(@{ Name = "PostgreSQL"; Port = 5432 }, @{ Name = "Redis"; Port = 16379 })) {
        $ready = $false
        for ($i = 0; $i -lt 20; $i++) {
            $client = New-Object System.Net.Sockets.TcpClient
            try {
                $iar = $client.BeginConnect("127.0.0.1", $svc.Port, $null, $null)
                if ($iar.AsyncWaitHandle.WaitOne(500) -and $client.Connected) {
                    $ready = $true
                    break
                }
            }
            catch { }
            finally { $client.Dispose() }
            Start-Sleep -Milliseconds 500
        }
        if ($ready) {
            Write-Host "    $($svc.Name) ready on localhost:$($svc.Port)" -ForegroundColor Green
        }
        else {
            Write-Warning "$($svc.Name) did not respond on localhost:$($svc.Port) within 10s; continuing startup."
        }
    }
}

# 5. Launch TradingAgent.Host.
Write-Host "==> Launching TradingAgent.Host at $Url ..." -ForegroundColor Cyan
Write-Host "    Health: $Url/health   |   Status: $Url/status" -ForegroundColor DarkCyan
Write-Host ""

if ($Watch) {
    dotnet watch run --project src/TradingAgent.Host --urls $Url
}
else {
    dotnet run --project src/TradingAgent.Host --urls $Url
}
