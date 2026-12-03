# One-shot: put the 2026-10-18 desk fixes (skipped-add records, optional maxRiskUsd on a management scale_in, drawings behind the candles and locked by default) into the running NinjaTrader.
# Run it yourself from a normal PowerShell window:
#   powershell -ExecutionPolicy Bypass -File <repo>\scripts\apply-desk-fix-2026-10-18.ps1
#
# What it does, in order (nothing else):
#   1. checks the repo is on branch claude/drawing-layer-lock (or claude/desk-issues-2026-10-18) and clean
#   2. type-checks the AddOn against NinjaTrader's DLLs (nothing installed)
#   3. rebuilds the MCP server (mcp-server\dist)
#   4. asks you to confirm, then runs install-addon.ps1 -Live -Wait: copies only our changed files, NinjaTrader recompiles, the bridge restarts
# Effects of step 4: any armed plan is disarmed (BRIDGE_RESTARTED), including p_0062; open positions and their stops stay.
# It places no order and changes no setting. It never touches the 30-second chart.
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
Set-Location $root

$branch = (git rev-parse --abbrev-ref HEAD).Trim()
if ($branch -notin 'claude/desk-issues-2026-10-18', 'claude/drawing-layer-lock') {
    Write-Host "Stopped: this repo is on '$branch', not claude/drawing-layer-lock (or claude/desk-issues-2026-10-18). Run: git switch claude/drawing-layer-lock" -ForegroundColor Red
    exit 1
}
if ((git status --porcelain)) {
    Write-Host 'Stopped: the repo has uncommitted changes. Commit or stash them first.' -ForegroundColor Red
    exit 1
}

Write-Host '1/3 Type-checking the AddOn against NinjaTrader ...'
& powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'typecheck-addon.ps1')
if ($LASTEXITCODE -ne 0) { Write-Host 'Stopped: the type-check failed. Nothing was installed.' -ForegroundColor Red; exit 1 }

Write-Host '2/3 Rebuilding the MCP server ...'
Push-Location (Join-Path $root 'mcp-server')
try { & npm run build; if ($LASTEXITCODE -ne 0) { throw 'npm run build failed' } } finally { Pop-Location }

Write-Host ''
Write-Host '3/3 Install into the RUNNING NinjaTrader.' -ForegroundColor Yellow
Write-Host '    NinjaTrader will recompile and the bridge restarts. Armed plans (including p_0062) are disarmed; positions and stops stay.'
Write-Host '    Do it when you are flat or happy to re-arm any standing exit afterwards.'
$answer = Read-Host 'Type YES to install now (anything else cancels)'
if ($answer -ne 'YES') { Write-Host 'Cancelled. Nothing was installed.'; exit 0 }

& powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'install-addon.ps1') -Live -Wait
$code = $LASTEXITCODE
switch ($code) {
    0 { Write-Host 'Installed: the bridge restarted and answers. Restart your Claude/ChatGPT client so it loads the rebuilt MCP server.' -ForegroundColor Green }
    1 { Write-Host 'The bridge failed to start after the recompile: read the line above and the NinjaScript Editor.' -ForegroundColor Red }
    2 { Write-Host 'NinjaTrader did not recompile within 45 s: open the NinjaScript Editor and press F5 (look for a compile error).' -ForegroundColor Red }
    3 { Write-Host 'Refused: a plan is triggered (orders in flight). Try again when it is done.' -ForegroundColor Red }
    default { Write-Host "install-addon.ps1 exited with $code" -ForegroundColor Red }
}
exit $code
