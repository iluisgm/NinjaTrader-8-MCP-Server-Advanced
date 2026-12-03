<#
.SYNOPSIS
  Tests install.ps1 from an extracted release package against a FAKE NinjaTrader folder and a temporary data folder.

.DESCRIPTION
  Never touches a real NinjaTrader or the real %LOCALAPPDATA%\NT8AgentBridge. Runs on Windows PowerShell 5.1 and on
  PowerShell 7 (CI runs both). Scenarios: what-if, install, the server loads, reinstall, damaged package, upgrade,
  downgrade refused and allowed, -RegisterClaudeCode without Claude Code, uninstall keeps the data.

.EXAMPLE
  pwsh -File scripts/test-installer.ps1 -Package dist-release/nt8-agent-bridge-0.2.0
#>
param([Parameter(Mandatory = $true)][string]$Package)

Set-StrictMode -Version 2.0
$ErrorActionPreference = 'Continue'

$Package = (Resolve-Path -LiteralPath $Package).Path
# The command that starts this same PowerShell: powershell.exe (5.1), pwsh (7), or dotnet + pwsh.dll (dotnet tool).
function Get-PsCommand {
    foreach ($n in @('powershell.exe', 'pwsh.exe', 'pwsh')) {
        $c = Join-Path $PSHOME $n
        if (Test-Path -LiteralPath $c -PathType Leaf) { return , @($c) }
    }
    $dll = Join-Path $PSHOME 'pwsh.dll'
    if (Test-Path -LiteralPath $dll) { return , @((Get-Process -Id $PID).Path, $dll) }
    return , @((Get-Process -Id $PID).Path)
}
$ps = Get-PsCommand
$tmp = Join-Path ([IO.Path]::GetTempPath()) ('nt8-installer-test-' + [guid]::NewGuid().ToString('N'))
$nt = Join-Path $tmp 'NinjaTrader 8'
$custom = Join-Path (Join-Path $nt 'bin') 'Custom'
$data = Join-Path $tmp 'data'
New-Item -ItemType Directory -Force -Path $custom | Out-Null
New-Item -ItemType Directory -Force -Path $data | Out-Null
$env:NT8BRIDGE_DIR = $data
$version = (Get-Content -LiteralPath (Join-Path $Package 'VERSION') -Raw).Trim()
$script:fails = 0

function Check([string]$name, [bool]$ok, [string]$detail = '') {
    if ($ok) { Write-Host "ok    $name"; return }
    Write-Host "FAIL  $name"
    $script:fails++
    if ($detail) { Write-Host ('      ' + ($detail.Trim() -replace "`n", "`n      ")) }
}
function Run([string]$pkg, [string[]]$extra, [string]$ntDir = $nt) {
    $exe = $ps[0]
    $a = @($ps | Select-Object -Skip 1) + @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', (Join-Path $pkg 'install.ps1'), '-NinjaTraderDir', $ntDir) + $extra
    $out = (& $exe @a 2>&1 | Out-String)
    return @{ code = $LASTEXITCODE; out = $out }
}
function P([string[]]$parts) { $p = $parts[0]; foreach ($x in $parts[1..($parts.Length - 1)]) { $p = Join-Path $p $x }; return $p }
function InstalledVersion {
    $f = Join-Path $data 'installed.json'
    if (-not (Test-Path -LiteralPath $f)) { return '' }
    return [string](Get-Content -LiteralPath $f -Raw | ConvertFrom-Json).version
}
# A copy of the package with another VERSION (and its MANIFEST line updated), or with one damaged file.
function Copy-Package([string]$name) {
    $dst = Join-Path $tmp $name
    Copy-Item -LiteralPath $Package -Destination $dst -Recurse
    return $dst
}
function Set-PackageVersion([string]$pkg, [string]$v) {
    [IO.File]::WriteAllText((Join-Path $pkg 'VERSION'), "$v`n")
    $hash = (Get-FileHash -LiteralPath (Join-Path $pkg 'VERSION') -Algorithm SHA256).Hash.ToLowerInvariant()
    $m = Join-Path $pkg 'MANIFEST.sha256'
    $lines = Get-Content -LiteralPath $m | ForEach-Object { if ($_ -match '  VERSION$') { "$hash  VERSION" } else { $_ } }
    [IO.File]::WriteAllText($m, (($lines -join "`n") + "`n"))
}

$addonFile = P @($custom, 'AddOns', 'AgentBridge', 'AgentBridgeAddOn.cs')
$coreFile = P @($custom, 'AddOns', 'AgentBridge', 'Core', 'BridgeInfo.cs')
$helperFile = P @($custom, 'Indicators', 'AgentBridgeHelper.cs')
$serverJs = P @($data, 'app', 'mcp-server', 'dist', 'server.js')
$userConfig = Join-Path $data 'bridge.config.json'
[IO.File]::WriteAllText($userConfig, '{ "note": "user data, must survive every scenario" }')

Write-Host "Testing install.ps1 $version on PowerShell $($PSVersionTable.PSVersion) ($($ps -join ' '))"
Check 'package includes Telegram window guide' (Test-Path -LiteralPath (Join-Path $Package 'docs/TELEGRAM.md') -PathType Leaf)

# 1. What-if changes nothing.
$r = Run $Package @('-WhatIf')
Check 'what-if exits 0' ($r.code -eq 0) $r.out
Check 'what-if writes no NinjaTrader file' (-not (Test-Path -LiteralPath $addonFile))
Check 'what-if writes no installed.json' ((InstalledVersion) -eq '')
Check 'what-if writes no Telegram hint' (-not (Test-Path -LiteralPath (Join-Path $data 'telegram-launch.json')))

# 1b. No NinjaTrader folder: install-addon.ps1 refuses, and nothing else is installed.
$r = Run $Package @() (Join-Path $tmp 'no-such-NinjaTrader')
Check 'missing NinjaTrader folder exits 1' ($r.code -eq 1) $r.out
Check 'missing NinjaTrader folder is named' ($r.out -match 'custom folder not found')
Check 'missing NinjaTrader folder installs no MCP server' (-not (Test-Path -LiteralPath $serverJs))
Check 'missing NinjaTrader folder writes no installed.json' ((InstalledVersion) -eq '')

# 2. Fresh install. Old NinjaTrader-file backups are seeded first: only the 5 newest install-* are kept.
foreach ($i in 1..7) { New-Item -ItemType Directory -Force -Path (P @($data, 'backups', "install-20000101-00000$i")) | Out-Null }
$r = Run $Package @()
Check 'install exits 0' ($r.code -eq 0) $r.out
Check 'install says Installing' ($r.out -match "Installing NT8 Agent Bridge $([regex]::Escape($version))")
Check 'AddOn file installed' (Test-Path -LiteralPath $addonFile)
Check 'core file installed under AddOns\AgentBridge\Core' (Test-Path -LiteralPath $coreFile)
Check 'helper indicator installed' (Test-Path -LiteralPath $helperFile)
Check 'MCP server installed' (Test-Path -LiteralPath $serverJs)
Check 'installed.json records the version' ((InstalledVersion) -eq $version)
Check 'client setup printed' ($r.out -match 'claude mcp add -s user nt8')
Check 'Telegram hint records stable app, never extraction directory' (((Get-Content -LiteralPath (Join-Path $data 'telegram-launch.json') -Raw | ConvertFrom-Json).main) -eq (P @($data, 'app', 'mcp-server', 'dist', 'telegram', 'main.js')))

# Reuse the existing Windows PowerShell/PowerShell 7 CI matrix; no workflow permissions change is needed.
$global:LASTEXITCODE = 0
& (Join-Path $PSScriptRoot 'test-telegram-launch.ps1')
Check 'Telegram source/release launch-file cases passed' ($LASTEXITCODE -eq 0)

# 3. The installed MCP server loads with its bundled dependencies.
$url = 'file:///' + ($serverJs.Replace('\', '/').TrimStart('/')).Replace(' ', '%20')
$load = (& node --input-type=module -e "await import('$url'); console.log('server module loaded')" 2>&1 | Out-String)
Check 'installed MCP server module loads' ($load -match 'server module loaded')

# 4. Reinstall of the same version, and -RegisterClaudeCode without Claude Code on PATH.
$oldPath = $env:PATH
$sep = [IO.Path]::PathSeparator
$env:PATH = (($oldPath -split [regex]::Escape([string]$sep)) | Where-Object {
        $_ -and -not (Test-Path -LiteralPath (Join-Path $_ 'claude')) -and -not (Test-Path -LiteralPath (Join-Path $_ 'claude.exe')) -and
        -not (Test-Path -LiteralPath (Join-Path $_ 'claude.cmd'))
    }) -join $sep
$r = Run $Package @('-RegisterClaudeCode')
$env:PATH = $oldPath
Check 'reinstall exits 0' ($r.code -eq 0) $r.out
Check 'reinstall says Reinstalling' ($r.out -match 'Reinstalling')
Check 'missing claude is reported, not fatal' ($r.out -match 'claude \(Claude Code\) not found')
Check 'NinjaTrader files backed up' (@(Get-ChildItem -LiteralPath (Join-Path $data 'backups') -Directory -Filter 'install-*').Count -ge 1)
Check 'previous MCP server backed up' (@(Get-ChildItem -LiteralPath (Join-Path $data 'backups') -Directory -Filter 'mcp-server-*').Count -ge 1)
$kept = @(Get-ChildItem -LiteralPath (Join-Path $data 'backups') -Directory -Filter 'install-*' | ForEach-Object { $_.Name })
Check 'at most 5 NinjaTrader-file backups kept' ($kept.Count -le 5) ($kept -join ', ')
Check 'the oldest backups are removed first' (-not ($kept -contains 'install-20000101-000001') -and ($kept -contains 'install-20000101-000007')) ($kept -join ', ')

# 5. A damaged package changes nothing.
$bad = Copy-Package 'pkg-damaged'
Add-Content -LiteralPath (P @($bad, 'core', 'src', 'BridgeInfo.cs')) -Value '// damaged'
Set-PackageVersion $bad '99.0.0'
$r = Run $bad @()
Check 'damaged package exits 1' ($r.code -eq 1) $r.out
Check 'damaged file is named' ($r.out -match 'changed: core/src/BridgeInfo.cs')
Check 'damaged package leaves the installed version' ((InstalledVersion) -eq $version)

# 6. Upgrade to a newer version.
$v = [version]$version
$next = "$($v.Major).$($v.Minor).$($v.Build + 1)"
$up = Copy-Package 'pkg-next'
Set-PackageVersion $up $next
$r = Run $up @()
Check 'upgrade exits 0' ($r.code -eq 0) $r.out
Check 'upgrade says old -> new' ($r.out -match "Upgrading NT8 Agent Bridge $([regex]::Escape($version)) -> $([regex]::Escape($next))")
Check 'installed.json has the new version' ((InstalledVersion) -eq $next)

# 7. Downgrade is refused, then allowed with -AllowDowngrade.
$r = Run $Package @()
Check 'downgrade refused (exit 1)' ($r.code -eq 1) $r.out
Check 'downgrade refusal says nothing changed' ($r.out -match 'Nothing was changed')
Check 'refused downgrade keeps the newer version' ((InstalledVersion) -eq $next)
$r = Run $Package @('-AllowDowngrade')
Check '-AllowDowngrade exits 0' ($r.code -eq 0) $r.out
Check '-AllowDowngrade installs the older version' ((InstalledVersion) -eq $version)
Check 'at most 3 MCP server backups kept' (@(Get-ChildItem -LiteralPath (Join-Path $data 'backups') -Directory -Filter 'mcp-server-*').Count -le 3)

# 8. Uninstall removes our files and keeps the data.
$r = Run $Package @('-Uninstall')
Check 'uninstall exits 0' ($r.code -eq 0) $r.out
Check 'AddOn removed' (-not (Test-Path -LiteralPath (P @($custom, 'AddOns', 'AgentBridge'))))
Check 'helper removed' (-not (Test-Path -LiteralPath $helperFile))
Check 'MCP server removed' (-not (Test-Path -LiteralPath (P @($data, 'app', 'mcp-server'))))
Check 'installed.json removed' (-not (Test-Path -LiteralPath (Join-Path $data 'installed.json')))
Check 'user data kept' ((Test-Path -LiteralPath $userConfig) -and ((Get-Content -LiteralPath $userConfig -Raw) -match 'must survive'))

$resolvedFixture = [IO.Path]::GetFullPath($tmp)
$temporaryRoot = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\', '/') + [IO.Path]::DirectorySeparatorChar
if (-not $resolvedFixture.StartsWith($temporaryRoot, [StringComparison]::OrdinalIgnoreCase) -or -not (Split-Path $resolvedFixture -Leaf).StartsWith('nt8-installer-test-')) { throw 'Unsafe installer-fixture cleanup refused.' }
Remove-Item -LiteralPath $resolvedFixture -Recurse -Force -ErrorAction SilentlyContinue
if ($script:fails -gt 0) {
    Write-Host "$($script:fails) check(s) failed."
    exit 1
}
Write-Host 'All installer checks passed.'
exit 0
