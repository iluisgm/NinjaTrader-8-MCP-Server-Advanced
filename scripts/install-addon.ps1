<#
.SYNOPSIS
  Installs (or removes) the NT8 Agent Bridge source files in NinjaTrader's bin\Custom folder.

.DESCRIPTION
  NinjaTrader must be CLOSED (editing .cs files while it runs can duplicate generated code, DESIGN.md §6), except
  with -Live (below).
  Copies only our own files:
    core\src\**\*.cs                    -> bin\Custom\AddOns\AgentBridge\Core\   (sub-folders kept)
    addon\AddOns\AgentBridge\*.cs       -> bin\Custom\AddOns\AgentBridge\
    addon\Indicators\AgentBridgeHelper.cs -> bin\Custom\Indicators\AgentBridgeHelper.cs
  Before changing anything it backs up our previously installed files to
  %LOCALAPPDATA%\NT8AgentBridge\backups\install-<timestamp>\ (or NT8BRIDGE_DIR\backups\...); the 5 newest are kept.
  It never touches any other file: not NinjaTrader's project file (csproj), not Config.xml, not UI.xml, not workspaces
  or templates (CLAUDE.md RULE 4), and never addon\Probes.
  After installing: start NinjaTrader, open the NinjaScript Editor and compile (F5).

.PARAMETER Uninstall
  Remove our files (after backing them up).

.PARAMETER Live
  Update while NinjaTrader is RUNNING (owner, D-031): overwrites only the files whose content changed, never deletes,
  and never touches AgentBridgeHelper.cs (NinjaTrader inserts generated code into it; change it with NinjaTrader
  closed). NinjaTrader is expected to notice the changed files and compile by itself (PROBES §P7).

.PARAMETER Touch
  With -Live: also rewrite one AddOn file (same content, new time stamp) so NinjaTrader recompiles everything, including
  a helper installed earlier with NinjaTrader closed. NinjaTrader does not compile by itself at start (PROBES §P8).

.PARAMETER Wait
  With -Live: after copying, wait up to 45 s for NinjaTrader to recompile and restart the bridge, and report the result
  (so the owner does not need to press F5). Exit codes: 0 = the bridge restarted and answers /v1/status (its version is
  printed); 1 = the bridge failed to start (the log line is printed); 2 = no restart within 45 s ("NinjaTrader did not
  recompile (a compile error?)": look at the NinjaScript Editor). Warns first if a plan is armed or held: the recompile
  disarms it (BRIDGE_RESTARTED). Nothing changed → no recompile, exit 0.

.PARAMETER Force
  With -Live: install even while a plan is triggered (orders in flight). Normally refused (exit 3): the recompile would
  interrupt it.

.PARAMETER NinjaTraderDir
  The "NinjaTrader 8" user folder. Default: Documents\NinjaTrader 8.

.EXAMPLE
  powershell -ExecutionPolicy Bypass -File scripts\install-addon.ps1 -WhatIf
#>
[CmdletBinding(SupportsShouldProcess = $true)]
param(
    [switch]$Uninstall,
    [switch]$Live,
    [switch]$Touch,
    [switch]$Wait,
    [switch]$Force,
    [string]$NinjaTraderDir = (Join-Path ([Environment]::GetFolderPath('MyDocuments')) 'NinjaTrader 8')
)

Set-StrictMode -Version 2.0
$ErrorActionPreference = 'Stop'

# 1. NinjaTrader must be closed (except -Live, D-031).
if ($Live -and $Uninstall) {
    Write-Host '-Live cannot be combined with -Uninstall.'
    exit 1
}
if ($Wait -and -not $Live) {
    Write-Host '-Wait is for -Live (a closed install is compiled when you start NinjaTrader).'
    exit 1
}
if (-not $Live -and (Get-Process -Name NinjaTrader -ErrorAction SilentlyContinue)) {
    Write-Host 'Close NinjaTrader first.'
    exit 1
}

$repo = Split-Path -Parent $PSScriptRoot
$custom = Join-Path (Join-Path $NinjaTraderDir 'bin') 'Custom'
if (-not (Test-Path -LiteralPath $custom -PathType Container)) {
    Write-Host "NinjaTrader custom folder not found: $custom"
    exit 1
}

# Our only destinations.
$addonDst = Join-Path (Join-Path $custom 'AddOns') 'AgentBridge'
$helperDst = Join-Path (Join-Path $custom 'Indicators') 'AgentBridgeHelper.cs'

$dataDir = if ($env:NT8BRIDGE_DIR) { $env:NT8BRIDGE_DIR } else { Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'NT8AgentBridge' }
$stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
$backup = Join-Path (Join-Path $dataDir 'backups') "install-$stamp"

function Save-TelegramLaunchHint {
    if (-not $PSCmdlet.ShouldProcess((Join-Path $dataDir 'telegram-launch.json'), 'record optional Telegram program path')) { return }
    try { . (Join-Path $PSScriptRoot 'lib-telegram-launch.ps1'); [void](Write-TelegramLaunchFile -DataDirectory $dataDir -Repository $repo) }
    catch { Write-Host 'Telegram program hint unavailable; use Browse in the Telegram tab. The AddOn install is independent.' }
}

function Backup-Ours {
    $any = $false
    if (Test-Path -LiteralPath $addonDst) {
        $dst = Join-Path (Join-Path $backup 'AddOns') 'AgentBridge'
        New-Item -ItemType Directory -Force -Path (Split-Path -Parent $dst) -WhatIf:$WhatIfPreference | Out-Null
        Copy-Item -LiteralPath $addonDst -Destination $dst -Recurse -WhatIf:$WhatIfPreference
        $any = $true
    }
    if (Test-Path -LiteralPath $helperDst) {
        $dst = Join-Path (Join-Path $backup 'Indicators') 'AgentBridgeHelper.cs'
        New-Item -ItemType Directory -Force -Path (Split-Path -Parent $dst) -WhatIf:$WhatIfPreference | Out-Null
        Copy-Item -LiteralPath $helperDst -Destination $dst -WhatIf:$WhatIfPreference
        $any = $true
    }
    if ($any) { Write-Host "backup:  $backup" } else { Write-Host 'backup:  nothing installed yet' }
    # Keep the 5 newest install-* backups (the names sort by time).
    $root = Join-Path $dataDir 'backups'
    if (-not $WhatIfPreference -and (Test-Path -LiteralPath $root)) {
        Get-ChildItem -LiteralPath $root -Directory -Filter 'install-*' | Sort-Object Name -Descending |
            Select-Object -Skip 5 | ForEach-Object { Remove-Item -LiteralPath $_.FullName -Recurse -Force }
    }
}

function Remove-Ours {
    if (Test-Path -LiteralPath $addonDst) {
        Get-ChildItem -LiteralPath $addonDst -Recurse -File | ForEach-Object { Write-Host "remove:  $($_.FullName)" }
        Remove-Item -LiteralPath $addonDst -Recurse -Force -WhatIf:$WhatIfPreference
    }
    if (Test-Path -LiteralPath $helperDst) {
        Write-Host "remove:  $helperDst"
        Remove-Item -LiteralPath $helperDst -Force -WhatIf:$WhatIfPreference
    }
}

function Copy-One([string]$src, [string]$dst) {
    New-Item -ItemType Directory -Force -Path (Split-Path -Parent $dst) -WhatIf:$WhatIfPreference | Out-Null
    Copy-Item -LiteralPath $src -Destination $dst -Force -WhatIf:$WhatIfPreference
    Write-Host "write:   $dst"
}

# SHA-256 of a file as upper-case hex. Not Get-FileHash: under -WhatIf, Windows PowerShell 5.1's Get-FileHash returns
# nothing (it reads the path through ForEach-Object, which honours -WhatIf).
function Get-Sha256([string]$path) {
    $sha = [System.Security.Cryptography.SHA256]::Create()
    $fs = [System.IO.File]::OpenRead($path)
    try { return [BitConverter]::ToString($sha.ComputeHash($fs)).Replace('-', '') } finally { $fs.Dispose(); $sha.Dispose() }
}

# -Live: overwrite only changed files, delete nothing, leave the helper alone.
function Update-One([string]$src, [string]$dst) {
    if ((Test-Path -LiteralPath $dst) -and ((Get-Sha256 $src) -eq (Get-Sha256 $dst))) { return 0 }
    Copy-One $src $dst
    return 1
}

function Get-Sources {
    $list = @()
    $coreSrc = Join-Path (Join-Path $repo 'core') 'src'
    $coreRoot = (Resolve-Path -LiteralPath $coreSrc).Path
    Get-ChildItem -LiteralPath $coreSrc -Recurse -File -Filter '*.cs' | ForEach-Object {
        $list += ,@($_.FullName, (Join-Path (Join-Path $addonDst 'Core') $_.FullName.Substring($coreRoot.Length).TrimStart('\', '/')))
    }
    $addonSrc = Join-Path (Join-Path (Join-Path $repo 'addon') 'AddOns') 'AgentBridge'
    Get-ChildItem -LiteralPath $addonSrc -File -Filter '*.cs' | ForEach-Object { $list += ,@($_.FullName, (Join-Path $addonDst $_.Name)) }
    return ,$list
}

# -Live: a plan whose orders are in flight (state "triggered": entry sent, stop maybe not confirmed yet) must not be
# interrupted by a recompile (it would end failed INTERRUPTED, possibly with a position and no stop; D-050). Refused
# unless -Force. Read-only look at plans.json.
function Get-TriggeredPlans {
    $file = Join-Path $dataDir 'plans.json'
    if (-not (Test-Path -LiteralPath $file)) { return @() }
    try {
        $doc = Get-Content -LiteralPath $file -Raw | ConvertFrom-Json
        # triggered (entry sent), or a management plan in the middle of an order action (actionInProgress, PLANS.md §9.4)
        return @($doc.plans | Where-Object { $_.state -eq 'triggered' -or ($_.PSObject.Properties.Name -contains 'actionInProgress' -and $_.actionInProgress) } | ForEach-Object { $_.planId })
    } catch {
        return @()
    }
}

# -Wait: plans the recompile would disarm (read-only look at plans.json).
function Show-ArmedWarning {
    $file = Join-Path $dataDir 'plans.json'
    if (-not (Test-Path -LiteralPath $file)) { return }
    try {
        $doc = Get-Content -LiteralPath $file -Raw | ConvertFrom-Json
        $armed = @($doc.plans | Where-Object { $_.state -eq 'armed' -or $_.state -eq 'held' })
        if ($armed.Count -gt 0) {
            $ids = ($armed | ForEach-Object { $_.planId + ' (' + $_.state + ')' }) -join ', '
            Write-Host "WARNING: the recompile disarms $ids (BRIDGE_RESTARTED)." -ForegroundColor Yellow
        }
    } catch {
        Write-Host "note:    could not read plans.json ($($_.Exception.Message)); armed plans unknown."
    }
}

# -Wait: the newest bridge log after $since shows "addon state Active", then "listening on" or "bridge start failed".
function Wait-Restart([datetime]$since) {
    $logs = Join-Path $dataDir 'logs'
    $deadline = (Get-Date).AddSeconds(45)
    $active = -1
    $lines = @()
    while ((Get-Date) -lt $deadline) {
        Start-Sleep -Milliseconds 500
        $log = Get-ChildItem -LiteralPath $logs -Filter 'bridge-*.log' -ErrorAction SilentlyContinue | Sort-Object LastWriteTime -Descending | Select-Object -First 1
        if ($null -eq $log) { continue }
        $lines = @(Get-Content -LiteralPath $log.FullName -ErrorAction SilentlyContinue)
        $active = -1
        for ($i = $lines.Count - 1; $i -ge 0; $i--) {
            $l = $lines[$i]
            if ($l -notmatch 'addon state Active') { continue }
            $t = [datetime]::MinValue
            if ([datetime]::TryParseExact($l.Substring(0, [Math]::Min(23, $l.Length)), 'yyyy-MM-dd HH:mm:ss.fff', [Globalization.CultureInfo]::InvariantCulture, [Globalization.DateTimeStyles]::None, [ref]$t) -and $t -ge $since) { $active = $i }
            break
        }
        if ($active -lt 0) { continue }
        for ($j = $active + 1; $j -lt $lines.Count; $j++) {
            if ($lines[$j] -match 'bridge start failed') {
                Write-Host 'The bridge FAILED to start after the recompile:' -ForegroundColor Red
                Write-Host ('  ' + $lines[$j])
                if ($j + 1 -lt $lines.Count) { Write-Host ('  ' + $lines[$j + 1]) }
                return 1
            }
            if ($lines[$j] -match 'listening on ') {
                try {
                    $status = (& (Join-Path $PSScriptRoot 'bridge-curl.ps1') GET /v1/status | Out-String | ConvertFrom-Json).data
                    Write-Host "Recompiled: bridge $($status.bridgeVersion) is running (API $($status.apiVersion))." -ForegroundColor Green
                    return 0
                } catch {
                    Write-Host "The bridge restarted but /v1/status did not answer: $($_.Exception.Message)"
                    return 1
                }
            }
        }
    }
    if ($active -ge 0) { Write-Host 'The AddOn restarted but the bridge did not report listening within 45 s. See the bridge log.'; return 1 }
    Write-Host 'NinjaTrader did not recompile (a compile error?). Look at the NinjaScript Editor.' -ForegroundColor Yellow
    return 2
}

if ($Live) {
    $inFlight = @(Get-TriggeredPlans)
    if ($inFlight.Count -gt 0 -and -not $Force) {
        Write-Host ("REFUSED: plan(s) " + ($inFlight -join ', ') + " have orders in flight (triggered, or a management action in progress). A recompile now would interrupt them. Wait until they are filled or failed, or use -Force.") -ForegroundColor Red
        exit 3
    }
    $since = Get-Date
    if ($Wait) { Show-ArmedWarning }
    Backup-Ours
    $changed = 0
    $sources = Get-Sources
    foreach ($pair in $sources) { $changed += Update-One $pair[0] $pair[1] }
    $wanted = @{}
    foreach ($pair in $sources) { $wanted[$pair[1].ToLowerInvariant()] = $true }
    if (Test-Path -LiteralPath $addonDst) {
        Get-ChildItem -LiteralPath $addonDst -Recurse -File -Filter '*.cs' | Where-Object { -not $wanted.ContainsKey($_.FullName.ToLowerInvariant()) } |
            ForEach-Object { Write-Host "stale:   $($_.FullName) (no longer in the repo; a closed install removes it)" }
    }
    if ($Touch) {
        $marker = Join-Path (Join-Path $addonDst 'Core') 'BridgeInfo.cs'
        if (Test-Path -LiteralPath $marker) {
            [System.IO.File]::WriteAllBytes($marker, [System.IO.File]::ReadAllBytes($marker))
            (Get-Item -LiteralPath $marker).LastWriteTime = Get-Date
            Write-Host "touch:   $marker (NinjaTrader recompiles)"
        }
    }
    Write-Host "Live update: $changed file(s) changed. The helper (AgentBridgeHelper.cs) is never updated live."
    Save-TelegramLaunchHint
    if ($Wait -and -not $WhatIfPreference) {
        if ($changed -eq 0 -and -not $Touch) { Write-Host 'Nothing changed: no recompile.'; exit 0 }
        Write-Host 'Waiting up to 45 s for NinjaTrader to recompile ...'
        exit (Wait-Restart $since)
    }
    exit 0
}

Backup-Ours
Remove-Ours
if ($Uninstall) {
    Write-Host 'Uninstalled. Start NinjaTrader and compile once (NinjaScript Editor, F5).'
    exit 0
}

# core\src\**\*.cs -> AddOns\AgentBridge\Core\ (keep sub-folders)
$coreSrc = Join-Path (Join-Path $repo 'core') 'src'
$coreDst = Join-Path $addonDst 'Core'
$coreRoot = (Resolve-Path -LiteralPath $coreSrc).Path
Get-ChildItem -LiteralPath $coreSrc -Recurse -File -Filter '*.cs' | ForEach-Object {
    $rel = $_.FullName.Substring($coreRoot.Length).TrimStart('\', '/')
    Copy-One $_.FullName (Join-Path $coreDst $rel)
}

# addon\AddOns\AgentBridge\*.cs -> AddOns\AgentBridge\
$addonSrc = Join-Path (Join-Path (Join-Path $repo 'addon') 'AddOns') 'AgentBridge'
if (Test-Path -LiteralPath $addonSrc) {
    Get-ChildItem -LiteralPath $addonSrc -File -Filter '*.cs' | ForEach-Object { Copy-One $_.FullName (Join-Path $addonDst $_.Name) }
} else {
    Write-Host "note:    $addonSrc does not exist yet (nothing to copy)"
}

# addon\Indicators\AgentBridgeHelper.cs -> Indicators\AgentBridgeHelper.cs
$helperSrc = Join-Path (Join-Path (Join-Path $repo 'addon') 'Indicators') 'AgentBridgeHelper.cs'
if (Test-Path -LiteralPath $helperSrc) {
    Copy-One $helperSrc $helperDst
} else {
    Write-Host "note:    $helperSrc does not exist yet (nothing to copy)"
}

Save-TelegramLaunchHint
Write-Host 'Installed. Start NinjaTrader, open New > NinjaScript Editor and compile (F5).'
