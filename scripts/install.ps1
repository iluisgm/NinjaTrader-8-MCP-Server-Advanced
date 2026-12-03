<#
.SYNOPSIS
  Installs, upgrades or removes NT8 Agent Bridge from an extracted release package.

.DESCRIPTION
  Run it from the extracted folder (nt8-agent-bridge-<version>\install.ps1), with NinjaTrader CLOSED (except -Live).
  In the repository this file is scripts\install.ps1; the release package puts it at its root (docs\RELEASING.md).

  1. Checks every file of the package against MANIFEST.sha256. A damaged or partial download changes nothing.
  2. Compares with the installed version (installed.json in the data folder): new install, upgrade, reinstall of the
     same version, or downgrade (refused unless -AllowDowngrade).
  3. NinjaTrader files: runs scripts\install-addon.ps1 from the package. It backs up first and copies only our own
     files; it never touches NinjaTrader's csproj, Config.xml, UI.xml, workspaces or templates (CLAUDE.md RULE 4).
  4. MCP server: copies it to <data>\app\mcp-server. The previous copy is moved to <data>\backups\ (the 3 newest are
     kept). The path is the same for every version, so an MCP client set up once keeps working after an upgrade.
  5. Registers the server in Claude Code only with -RegisterClaudeCode. Claude Desktop's config file is never edited:
     the script prints the lines to add.
  6. Writes installed.json. Your data (bridge.config.json, drawings, plans, alerts, logs, backups) is never touched.

  The data folder is %LOCALAPPDATA%\NT8AgentBridge, or NT8BRIDGE_DIR when it is set.

.PARAMETER Uninstall
  Remove the NinjaTrader files and the installed MCP server (after backups). Keeps your data.

.PARAMETER Live
  Update the NinjaTrader files while NinjaTrader runs (D-031): see scripts\install-addon.ps1 -Live.

.PARAMETER AllowDowngrade
  Install this package even when a newer version is installed.

.PARAMETER RegisterClaudeCode
  Also register (or, with -Uninstall, remove) the "nt8" MCP server in Claude Code, user scope.

.PARAMETER NinjaTraderDir
  The "NinjaTrader 8" user folder. Default: Documents\NinjaTrader 8.

.EXAMPLE
  powershell -ExecutionPolicy Bypass -File .\install.ps1 -WhatIf
.EXAMPLE
  powershell -ExecutionPolicy Bypass -File .\install.ps1 -RegisterClaudeCode
#>
[CmdletBinding(SupportsShouldProcess = $true)]
param(
    [switch]$Uninstall,
    [switch]$Live,
    [switch]$AllowDowngrade,
    [switch]$RegisterClaudeCode,
    [string]$NinjaTraderDir = (Join-Path ([Environment]::GetFolderPath('MyDocuments')) 'NinjaTrader 8')
)

Set-StrictMode -Version 2.0
$ErrorActionPreference = 'Stop'

$pkg = $PSScriptRoot
$versionFile = Join-Path $pkg 'VERSION'
$manifest = Join-Path $pkg 'MANIFEST.sha256'
if (-not (Test-Path -LiteralPath $versionFile) -or -not (Test-Path -LiteralPath $manifest)) {
    Write-Host 'Run install.ps1 from an extracted release package: it needs VERSION and MANIFEST.sha256 next to it.'
    Write-Host 'From a clone of the repository, use scripts\install-addon.ps1 instead (docs\INSTALL.md, "From source").'
    exit 1
}
$version = (Get-Content -LiteralPath $versionFile -Raw).Trim()
if ($version -notmatch '^\d+\.\d+\.\d+$') {
    Write-Host "VERSION is not x.y.z: '$version'"
    exit 1
}
if ($Live -and $Uninstall) {
    Write-Host '-Live cannot be combined with -Uninstall.'
    exit 1
}

$dataDir = if ($env:NT8BRIDGE_DIR) { $env:NT8BRIDGE_DIR } else { Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'NT8AgentBridge' }
$appDir = Join-Path $dataDir 'app'
$mcpDst = Join-Path $appDir 'mcp-server'
$entry = Join-Path (Join-Path $mcpDst 'dist') 'index.js'
$backups = Join-Path $dataDir 'backups'
$stateFile = Join-Path $dataDir 'installed.json'
$stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
$addonScript = Join-Path (Join-Path $pkg 'scripts') 'install-addon.ps1'

function Get-InstalledVersion {
    if (-not (Test-Path -LiteralPath $stateFile)) { return '' }
    try { return [string](Get-Content -LiteralPath $stateFile -Raw | ConvertFrom-Json).version } catch { return '' }
}

# SHA-256 of a file as upper-case hex. Not Get-FileHash: under -WhatIf, Windows PowerShell 5.1's Get-FileHash returns
# nothing (it reads the path through ForEach-Object, which honours -WhatIf).
function Get-Sha256([string]$path) {
    $sha = [System.Security.Cryptography.SHA256]::Create()
    $fs = [System.IO.File]::OpenRead($path)
    try { return [BitConverter]::ToString($sha.ComputeHash($fs)).Replace('-', '') } finally { $fs.Dispose(); $sha.Dispose() }
}

# Every file listed in MANIFEST.sha256 must exist with the same SHA-256.
function Test-Package {
    $bad = 0
    $count = 0
    foreach ($line in (Get-Content -LiteralPath $manifest)) {
        if ($line -notmatch '^([0-9a-fA-F]{64}) [ *](.+)$') { continue }   # text (two spaces) or binary (' *') marker
        $hash = $Matches[1].ToUpperInvariant()
        $rel = $Matches[2]
        $count++
        $path = Join-Path $pkg ($rel.Replace('/', [IO.Path]::DirectorySeparatorChar))
        if (-not (Test-Path -LiteralPath $path -PathType Leaf)) {
            Write-Host "missing: $rel"
            $bad++
        } elseif ((Get-Sha256 $path) -ne $hash) {
            Write-Host "changed: $rel"
            $bad++
        }
    }
    if ($count -eq 0) {
        Write-Host 'MANIFEST.sha256 lists no files.'
        return $false
    }
    if ($bad -gt 0) {
        Write-Host "The package is damaged ($bad of $count files). Download it again and extract it to an empty folder. Nothing was changed."
        return $false
    }
    Write-Host "package: $count files verified"
    return $true
}

function Get-NodeMajor {
    if (-not (Get-Command node -ErrorAction SilentlyContinue)) { return 0 }
    $v = [string](& node --version)
    if ($v -match '^v(\d+)\.') { return [int]$Matches[1] }
    return 0
}

# Runs the package's install-addon.ps1 in this process (its "exit" ends only that script) and returns its exit code.
function Invoke-AddonScript([hashtable]$extra) {
    $params = @{ NinjaTraderDir = $NinjaTraderDir; WhatIf = [bool]$WhatIfPreference }
    foreach ($k in $extra.Keys) { $params[$k] = $extra[$k] }
    $global:LASTEXITCODE = 0
    & $addonScript @params | Out-Host
    return $LASTEXITCODE
}

# Moves the installed MCP server to backups\ and keeps the 3 newest of those backups.
function Backup-Mcp {
    if (-not (Test-Path -LiteralPath $mcpDst)) { return }
    $bk = Join-Path $backups "mcp-server-$stamp"
    if ($PSCmdlet.ShouldProcess($mcpDst, "move to $bk")) {
        New-Item -ItemType Directory -Force -Path $backups | Out-Null
        Move-Item -LiteralPath $mcpDst -Destination $bk
        Write-Host "backup:  $bk"
        Get-ChildItem -LiteralPath $backups -Directory -Filter 'mcp-server-*' | Sort-Object Name -Descending |
            Select-Object -Skip 3 | ForEach-Object { Remove-Item -LiteralPath $_.FullName -Recurse -Force }
    }
}

# Native commands must not stop the script on stderr output (Windows PowerShell 5.1).
function Invoke-Claude([string[]]$claudeArgs) {
    $old = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try { & claude @claudeArgs *> $null; return $LASTEXITCODE } finally { $ErrorActionPreference = $old }
}

function Show-ClientSetup {
    $json = $entry.Replace('\', '\\')
    Write-Host ''
    Write-Host 'MCP client setup (the path stays the same for every version):'
    Write-Host "  Claude Code:    claude mcp add -s user nt8 -- node `"$entry`""
    Write-Host '  Claude Desktop: add to claude_desktop_config.json, then restart Claude Desktop:'
    Write-Host "    { `"mcpServers`": { `"nt8`": { `"command`": `"node`", `"args`": [`"$json`"] } } }"
}

$old = Get-InstalledVersion

# ---- Uninstall -------------------------------------------------------------------------------------------------------
if ($Uninstall) {
    if ($old) { Write-Host "Uninstalling NT8 Agent Bridge $old" } else { Write-Host 'Uninstalling NT8 Agent Bridge (no installed.json found)' }
    $code = Invoke-AddonScript @{ Uninstall = $true }
    if ($code -ne 0) { exit $code }
    Backup-Mcp
    if ((Test-Path -LiteralPath $stateFile) -and $PSCmdlet.ShouldProcess($stateFile, 'remove')) { Remove-Item -LiteralPath $stateFile -Force }
    if ($RegisterClaudeCode) {
        if (-not (Get-Command claude -ErrorAction SilentlyContinue)) {
            Write-Host 'claude (Claude Code) not found: remove the "nt8" MCP server from your client by hand.'
        } elseif ($PSCmdlet.ShouldProcess('Claude Code (user scope)', 'remove the nt8 MCP server')) {
            [void](Invoke-Claude @('mcp', 'remove', 'nt8', '-s', 'user'))
            Write-Host 'Claude Code: nt8 removed.'
        }
    } else {
        Write-Host 'Remove the "nt8" MCP server from your MCP client (Claude Code: claude mcp remove nt8 -s user).'
    }
    Write-Host "Your data is kept in $dataDir (delete it by hand if you want)."
    exit 0
}

# ---- Install / upgrade -----------------------------------------------------------------------------------------------
if (-not (Test-Package)) { exit 1 }
if ($old) {
    $cmp = 0
    try { $cmp = ([version]$version).CompareTo([version]$old) } catch { $cmp = 1 }
    if ($cmp -gt 0) {
        Write-Host "Upgrading NT8 Agent Bridge $old -> $version"
    } elseif ($cmp -eq 0) {
        Write-Host "Reinstalling NT8 Agent Bridge $version"
    } elseif ($AllowDowngrade) {
        Write-Host "Downgrading NT8 Agent Bridge $old -> $version (-AllowDowngrade)"
    } else {
        Write-Host "Version $old is installed, newer than this package ($version). Nothing was changed. Use -AllowDowngrade to install it anyway."
        exit 1
    }
} else {
    Write-Host "Installing NT8 Agent Bridge $version"
}

$nodeMajor = Get-NodeMajor
if ($nodeMajor -lt 20) {
    Write-Host 'Node.js 20 or newer is needed for the MCP server (https://nodejs.org). Install it, then run this again. Nothing was changed.'
    exit 1
}

# NinjaTrader files first: install-addon.ps1 refuses (and nothing else changes) while NinjaTrader runs, unless -Live.
$code = Invoke-AddonScript @{ Live = [bool]$Live }
if ($code -ne 0) { exit $code }

Backup-Mcp
if ($PSCmdlet.ShouldProcess($mcpDst, 'copy the MCP server')) {
    New-Item -ItemType Directory -Force -Path $appDir | Out-Null
    Copy-Item -LiteralPath (Join-Path $pkg 'mcp-server') -Destination $mcpDst -Recurse
    Write-Host "write:   $mcpDst"
}

if ($PSCmdlet.ShouldProcess($stateFile, "record version $version")) {
    New-Item -ItemType Directory -Force -Path $dataDir | Out-Null
    $state = [ordered]@{
        version        = $version
        previous       = $old
        installedAt    = (Get-Date).ToString('o')
        ninjaTraderDir = $NinjaTraderDir
        mcpServer      = $entry
    }
    $state | ConvertTo-Json | Set-Content -LiteralPath $stateFile -Encoding UTF8
}

if ($PSCmdlet.ShouldProcess((Join-Path $dataDir 'telegram-launch.json'), 'record stable Telegram program path')) {
    try {
        . (Join-Path (Join-Path $pkg 'scripts') 'lib-telegram-launch.ps1')
        [void](Write-TelegramLaunchFile -DataDirectory $dataDir -InstalledMain (Join-Path $mcpDst 'dist/telegram/main.js'))
    } catch { Write-Host 'Telegram program hint unavailable; choose the installed main.js with Browse. The MCP install is independent.' }
}

if ($RegisterClaudeCode) {
    if (-not (Get-Command claude -ErrorAction SilentlyContinue)) {
        Write-Host 'claude (Claude Code) not found on PATH: register the server by hand (below).'
    } elseif ($PSCmdlet.ShouldProcess('Claude Code (user scope)', 'register the nt8 MCP server')) {
        [void](Invoke-Claude @('mcp', 'remove', 'nt8', '-s', 'user'))
        $code = Invoke-Claude @('mcp', 'add', '-s', 'user', 'nt8', '--', 'node', $entry)
        if ($code -eq 0) { Write-Host 'Claude Code: nt8 registered (user scope).' } else { Write-Host "Claude Code: registration failed (exit $code); register by hand (below)." }
    }
}
Show-ClientSetup

Write-Host ''
if ($WhatIfPreference) {
    Write-Host "What-if run: nothing was changed."
} else {
    Write-Host "Done: NT8 Agent Bridge $version."
    if (-not $Live) { Write-Host 'Next: start NinjaTrader, then compile once (New > NinjaScript Editor, F5), or run: powershell -ExecutionPolicy Bypass -File .\scripts\install-addon.ps1 -Live -Touch' }
    Write-Host 'Restart your MCP client so it loads the new server.'
}
exit 0
