param(
    [string]$OutDir = "docs\screenshots\manual"
)

$ErrorActionPreference = "Stop"
$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
$resolvedOut = if ([System.IO.Path]::IsPathRooted($OutDir)) { $OutDir } else { Join-Path $repoRoot $OutDir }
New-Item -ItemType Directory -Force -Path $resolvedOut | Out-Null

Write-Host "Capturing manual screenshots to: $resolvedOut" -ForegroundColor Cyan
Get-Process PowerSimBuilder -ErrorAction SilentlyContinue | Stop-Process -Force

$env:PSB_MANUAL_SCREENSHOT_DIR = $resolvedOut
try {
    dotnet test (Join-Path $repoRoot "tests\PowerSimBuilder.UITests\PowerSimBuilder.UITests.csproj") `
        --filter "Category=Screenshot" `
        --logger "console;verbosity=normal"
    if ($LASTEXITCODE -ne 0) {
        throw "Screenshot E2E tests failed with exit code $LASTEXITCODE"
    }
}
finally {
    Remove-Item Env:\PSB_MANUAL_SCREENSHOT_DIR -ErrorAction SilentlyContinue
}

# Copy latest 01..03 baseline captures from Screenshots\ to fixed filenames
$binShots = Join-Path $repoRoot "tests\PowerSimBuilder.UITests\bin\Debug\net10.0-windows\Screenshots"
if (Test-Path $binShots) {
    foreach ($prefix in @("01_app_initial", "02_python_editor", "03_demo_canvas")) {
        $latest = Get-ChildItem $binShots -Filter "$prefix*.png" |
            Sort-Object LastWriteTime -Descending |
            Select-Object -First 1
        if ($latest) {
            Copy-Item $latest.FullName (Join-Path $resolvedOut "$prefix.png") -Force
        }
    }
}

Write-Host "`nGenerated manual screenshots:" -ForegroundColor Green
Get-ChildItem $resolvedOut -Filter "*.png" | Sort-Object Name |
    Select-Object Name, Length, LastWriteTime | Format-Table -AutoSize
