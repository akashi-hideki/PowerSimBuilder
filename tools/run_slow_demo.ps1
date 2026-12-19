param(
    [int]$StepDelayMs = 1300
)

$ErrorActionPreference = "Stop"
$repo = Split-Path -Parent $PSScriptRoot
Set-Location $repo

Get-Process PowerSimBuilder -ErrorAction SilentlyContinue | Stop-Process -Force

$env:PSB_RUN_SLOW_DEMO = "1"
$env:PSB_DEMO_STEP_DELAY_MS = [string]$StepDelayMs

Write-Host "[SlowDemo] Running live GUI walkthrough (StepDelayMs=$StepDelayMs ms)..." -ForegroundColor Cyan
dotnet test "$repo\tests\PowerSimBuilder.UITests\PowerSimBuilder.UITests.csproj" `
    -c Release `
    --filter "FullyQualifiedName~SlowMotionDemoTests" `
    --logger "console;verbosity=detailed"
