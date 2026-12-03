# Runs the three drawing probes on one chart and saves what they find (design/PROBES.md P15, P16, P17):
#   P15  can a drawing go BELOW the candles? (z-order variants; you look and answer)
#   P16  can a bridge drawing be dragged with the mouse? (six variants; you try to drag, the probe reports MOVED / NOT MOVED)
#   P17  can a button be added to the chart window's toolbar? (visual tree dump, then one test button)
#
# Run it yourself from a normal PowerShell window, NinjaTrader running with a Sim or Playback chart that has the Agent Bridge helper
# (use the 1-minute chart, NOT the 30-second strategy chart):
#   powershell -ExecutionPolicy Bypass -File <repo>\scripts\run-drawing-probes.ps1 -ChartId c1
#
# It copies three temporary files into bin\Custom\AddOns\AgentBridge, runs the commands one by one, then deletes the files again.
# The probes only draw and remove objects tagged PROBE15_ / PROBE16_ and one toolbar button; they place no order and change no setting.
# Results are written to  <bridge folder>\probe-results-<time>.txt  (local only). Send me that file.
param([string]$ChartId = 'c1', [ValidateSet('all', 'p15', 'p16', 'p17')][string]$Only = 'all')   # -Only p17 reruns just the toolbar probe
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$docs = [Environment]::GetFolderPath('MyDocuments')
$addons = Join-Path $docs 'NinjaTrader 8\bin\Custom\AddOns\AgentBridge'
$bridgeDir = if ($env:NT8BRIDGE_DIR) { $env:NT8BRIDGE_DIR } else { Join-Path $env:LOCALAPPDATA 'NT8AgentBridge' }
$probes = 'AgentBridgeDrawingProbe.cs', 'AgentBridgeDragProbe.cs', 'AgentBridgeToolbarProbe.cs'
if (-not (Test-Path $addons)) { Write-Host "Stopped: $addons not found (is the bridge installed?)" -ForegroundColor Red; exit 1 }
if (-not (Test-Path $bridgeDir)) { Write-Host "Stopped: $bridgeDir not found (is NinjaTrader running with the bridge?)" -ForegroundColor Red; exit 1 }
$out = Join-Path $bridgeDir ('probe-results-' + (Get-Date -Format 'yyyyMMdd-HHmmss') + '.txt')
function Log($t) { Add-Content -Path $out -Value $t -Encoding UTF8; Write-Host $t }

Write-Host "Chart: $ChartId. This copies 3 temporary probe files into NinjaTrader's AddOns folder." -ForegroundColor Yellow
Write-Host 'NinjaTrader will recompile (the bridge restarts: armed plans are disarmed, positions stay). Do not use the 30-second chart.'
if ((Read-Host 'Type YES to continue') -ne 'YES') { Write-Host 'Cancelled. Nothing was copied.'; exit 0 }

foreach ($p in $probes) {
    $src = Join-Path $root "addon\Probes\$p"
    $dst = Join-Path $addons $p
    # unchanged files are not copied again: a new time stamp would make NinjaTrader recompile and restart the bridge for nothing
    if (-not (Test-Path $dst) -or (Get-FileHash $src).Hash -ne (Get-FileHash $dst).Hash) { Copy-Item $src $dst -Force }
}
Write-Host 'Probe files copied. Waiting for NinjaTrader to compile them (open the NinjaScript Editor and press F5 if nothing happens in 60 s) ...'

function Run-Probe([string]$name, [string]$command) {
    $go = Join-Path $bridgeDir "probe-$name.go"
    $res = Join-Path $bridgeDir "probe-$name-$command.txt"
    # right after a recompile the charts are not registered yet ("No open chart" / "no ready helper"): wait and try again, up to 6 times
    for ($try = 1; $try -le 6; $try++) {
        if (Test-Path $res) { Remove-Item $res -Force }
        Set-Content -Path $go -Value "$command $ChartId" -Encoding ASCII
        $text = $null
        for ($i = 0; $i -lt 90; $i++) {
            Start-Sleep -Seconds 1
            if (Test-Path $res) { Start-Sleep -Milliseconds 300; $text = Get-Content $res -Raw; break }
        }
        if ($null -eq $text) {
            Remove-Item $go -Force -ErrorAction SilentlyContinue
            Log "===== $name ${command}: NO ANSWER in 90 s (probe not compiled? press F5 in the NinjaScript Editor and rerun) ====="
            return $false
        }
        if (($text -match 'No open chart') -or ($text -match 'no ready helper') -or ($text -match 'no chart ')) {
            Write-Host "  charts not ready yet (try $try of 6); waiting 10 s ..."
            Start-Sleep -Seconds 10
            continue
        }
        Log "===== $name $command ====="; Log $text
        return $true
    }
    Log "===== $name ${command}: the chart '$ChartId' never became available. Check the id with the 1-minute chart's tab, or ask me to list the charts. ====="
    return $false
}
function Ask([string]$q) { $a = Read-Host $q; Log "ANSWER: $q -> $a"; return $a }

try {
    Log "Drawing probes $(Get-Date -Format s) chart $ChartId"
    if ($Only -in 'all', 'p15') {
    if (-not (Run-Probe 'p15' 'dump')) { throw 'probe P15 did not answer' }
    [void](Run-Probe 'p15' 'z')
    Write-Host ''
    Write-Host 'P15: look at the chart. Six coloured rectangles (magenta fill, cyan border) sit over the last bars, oldest = variant 0.' -ForegroundColor Cyan
    Write-Host 'Variants: 0 default, 1 AlwaysDrawnFirst, 2 Normal ZOrder below lowest, 3 Normal -100000, 4 AlwaysDrawnLast (control, on top), 5 hidden (control).'
    [void](Ask 'P15: which variant numbers show the CANDLES drawn OVER the rectangle? (e.g. 1,2,3 or none)')
    [void](Run-Probe 'p15' 'cleanup')
    }

    if ($Only -in 'all', 'p16') {
    Write-Host ''
    Write-Host 'P16: first draw ONE rectangle by hand on the chart (any place), then continue.' -ForegroundColor Cyan
    [void](Read-Host 'Press Enter when the hand rectangle is drawn')
    [void](Run-Probe 'p16' 'dump')
    [void](Run-Probe 'p16' 'drag')
    Write-Host 'P16: try to DRAG each of the six PROBE16 rectangles with the mouse (grab an edge or the body). Move each a little.' -ForegroundColor Cyan
    [void](Read-Host 'Press Enter when you tried all six')
    [void](Run-Probe 'p16' 'report')
    [void](Ask 'P16: which numbers (0-5) could you drag? (e.g. 1,3 or none)')
    [void](Run-Probe 'p16' 'cleanup')
    }

    if ($Only -in 'all', 'p17') {
    Write-Host ''
    Write-Host 'P17: toolbar. Reading the chart window layout, then adding one test button.' -ForegroundColor Cyan
    [void](Run-Probe 'p17' 'tree')
    [void](Run-Probe 'p17' 'items')
    [void](Run-Probe 'p17' 'add')
    [void](Ask 'P17: do you see a button labelled P17 in the chart toolbar (top icon row)? yes/no, and where')
    [void](Run-Probe 'p17' 'remove')
    }
}
finally {
    Write-Host ''
    Write-Host 'Removing the temporary probe files ...'
    foreach ($p in $probes) { Remove-Item (Join-Path $addons $p) -Force -ErrorAction SilentlyContinue }
    Write-Host 'Done. NinjaTrader will recompile without them (press F5 in the NinjaScript Editor if it does not).' -ForegroundColor Green
    Write-Host "Results: $out  (send me this file)"
}
