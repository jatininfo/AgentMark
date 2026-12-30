$ErrorActionPreference = "Stop"
$RepoRoot = Resolve-Path (Join-Path $PSScriptRoot "..")
$BuildFile = Join-Path $RepoRoot "BUILD_NUMBER"

$current = 0
if (Test-Path $BuildFile) {
    $raw = (Get-Content $BuildFile -Raw).Trim()
    [void][int]::TryParse($raw, [ref]$current)
}

$next = $current + 1
Set-Content -Path $BuildFile -Value $next -NoNewline
Add-Content -Path $BuildFile -Value ""

Write-Output $next
