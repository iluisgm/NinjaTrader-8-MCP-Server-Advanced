<#
.SYNOPSIS
  Runs on THIS PC the same checks the GitHub CI runs, against a throwaway copy of any commit. Free, private, no GitHub minutes.

.DESCRIPTION
  The checks run in a temporary git worktree of the chosen commit, so your live checkout (the folder your MCP clients run from) is
  never switched, built or modified. It uses the repository's history read-only for the secret scan. It installs nothing into
  NinjaTrader, starts no bridge, calls no nt8 tool and talks to no real service: the contract suite uses the in-process fake only
  (CONTRACT_USE_FAKE and CONTRACT_ALLOW_WRITES are set inside this process and restored afterwards).

  Steps (ids for -Skip):
    core       C# core: Release build (net48 + net8.0, warnings are errors), unit tests, NuGet vulnerabilities, no 'using NinjaTrader' in core/src
    versions   one version everywhere (scripts/version.mjs check) and the generated context pack is current
    node       MCP server: npm ci, typecheck, npm audit (high or worse fails), unit tests, contract tests vs the fake, build
    addon      AddOn type-check against the NinjaTrader DLLs on this PC (installs nothing). Skipped if NinjaTrader is not installed
    package    release zip build (needs bash, e.g. Git for Windows) and its checksum
    installer  test-installer.ps1 against the extracted zip on Windows PowerShell 5.1 and, if present, PowerShell 7 (fake NinjaTrader folder)
    secrets    gitleaks over every commit of every branch, with the repo's .gitleaks.toml (same as CI). Needs gitleaks 8.24.2

  Exit code: 0 = nothing failed (skips are listed), 1 = at least one step failed, 2 = bad arguments or setup.

.PARAMETER Ref
  Commit, branch or tag to check. Default HEAD. Use origin/<branch> after 'git fetch' to check a pull request branch.

.PARAMETER Gitleaks
  Path to gitleaks.exe. Default: the one on PATH, or the NT8_GITLEAKS environment variable.

.PARAMETER Skip
  Step ids to skip, e.g. -Skip package,installer.

.PARAMETER Keep
  Keep the temporary copy and the logs (their folder is printed). Otherwise the copy is removed; logs are kept in %TEMP%.

.EXAMPLE
  powershell -ExecutionPolicy Bypass -File scripts\check-all.ps1 -Ref origin/codex/tgw-4 -Gitleaks C:\tools\gitleaks.exe
#>
[CmdletBinding()]
param(
    [string]$Ref = 'HEAD',
    [string]$Gitleaks,
    [string[]]$Skip = @(),
    [switch]$Keep
)

Set-StrictMode -Version 2.0
$ErrorActionPreference = 'Continue'   # native programs write progress to stderr; failures are judged by exit code only

$repo = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).Path
$results = New-Object System.Collections.ArrayList
$stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
$logs = Join-Path ([IO.Path]::GetTempPath()) ("nt8-check-logs-" + $stamp)
New-Item -ItemType Directory -Path $logs -Force | Out-Null

function Add-Result([string]$id, [string]$status, [string]$note) {
    [void]$results.Add([pscustomobject]@{ Step = $id; Status = $status; Note = $note })
    $color = switch ($status) { 'PASS' { 'Green' } 'FAIL' { 'Red' } default { 'Yellow' } }
    Write-Host ('{0,-5} {1,-10} {2}' -f $status, $id, $note) -ForegroundColor $color
}

# Runs a native command in $cwd, logs everything, returns the exit code. Output is not echoed (see the log on failure).
function Invoke-Logged([string]$name, [string]$cwd, [scriptblock]$command) {
    $log = Join-Path $logs ($name + '.log')
    Push-Location -LiteralPath $cwd
    try {
        $global:LASTEXITCODE = 0
        & $command *>&1 | Out-File -LiteralPath $log -Encoding utf8
        $code = $global:LASTEXITCODE
    } finally { Pop-Location }
    if ($code -ne 0) {
        Write-Host ("  --- last lines of " + $log) -ForegroundColor DarkGray
        Get-Content -LiteralPath $log -Tail 12 | ForEach-Object { Write-Host ('  ' + $_) -ForegroundColor DarkGray }
    }
    return $code
}

function Test-Skipped([string]$id) {
    if ($Skip -contains $id) { Add-Result $id 'SKIP' 'skipped by -Skip'; return $true }
    return $false
}

# ---- setup ----
$sha = (& git -C $repo rev-parse --verify ($Ref + '^{commit}') 2>$null)
if ($LASTEXITCODE -ne 0 -or -not $sha) { Write-Host "Unknown ref: $Ref (try 'git fetch' first)."; exit 2 }
$short = $sha.Substring(0, 8)
$work = Join-Path ([IO.Path]::GetTempPath()) ("nt8-check-" + $short + "-" + [guid]::NewGuid().ToString('N').Substring(0, 6))
Write-Host ("Checking {0} ({1}) in a throwaway copy: {2}" -f $Ref, $short, $work)
Write-Host ("Logs: " + $logs)
& git -C $repo worktree add --detach $work $sha *>$null
if ($LASTEXITCODE -ne 0) { Write-Host 'Could not create the temporary worktree.'; exit 2 }

$oldUse = $env:CONTRACT_USE_FAKE; $oldWrites = $env:CONTRACT_ALLOW_WRITES
try {
    # ---- core ----
    if (-not (Test-Skipped 'core')) {
        if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) { Add-Result 'core' 'SKIP' 'dotnet SDK not found' }
        else {
            $bad = @()
            if ((Invoke-Logged 'core-build' $work { dotnet build core/AgentBridge.Core.csproj -c Release }) -ne 0) { $bad += 'build' }
            if ((Invoke-Logged 'core-test' $work { dotnet test core/tests }) -ne 0) { $bad += 'tests' }
            [void](Invoke-Logged 'core-vuln' $work { dotnet list core/tests/AgentBridge.Core.Tests.csproj package --vulnerable --include-transitive })
            if (Select-String -LiteralPath (Join-Path $logs 'core-vuln.log') -Pattern 'has the following vulnerable packages' -Quiet) { $bad += 'vulnerable NuGet packages' }
            $ntRefs = Get-ChildItem -LiteralPath (Join-Path $work 'core/src') -Recurse -Filter *.cs | Select-String -Pattern '^\s*using\s+NinjaTrader' -List
            if ($ntRefs) { $bad += 'core references NinjaTrader' }
            if ($bad.Count -eq 0) { Add-Result 'core' 'PASS' 'build net48+net8.0, tests, NuGet audit, no NinjaTrader in core' }
            else { Add-Result 'core' 'FAIL' ($bad -join ', ') }
        }
    }

    # ---- versions ----
    if (-not (Test-Skipped 'versions')) {
        $bad = @()
        if (-not (Get-Command node -ErrorAction SilentlyContinue)) { $bad += 'node not found' }
        elseif ((Invoke-Logged 'versions' $work { node scripts/version.mjs check }) -ne 0) { $bad += 'version mismatch' }
        $py = Get-Command python -ErrorAction SilentlyContinue
        if ($py) { if ((Invoke-Logged 'context-pack' $work { python scripts/build_context_pack.py --check }) -ne 0) { $bad += 'context pack stale' } }
        else { Write-Host '  python not found: context-pack check not run' -ForegroundColor Yellow }
        if ($bad.Count -eq 0) { Add-Result 'versions' 'PASS' ('version check' + $(if ($py) { ' and context pack' } else { ' (context pack not run: no python)' })) }
        else { Add-Result 'versions' 'FAIL' ($bad -join ', ') }
    }

    # ---- node ----
    if (-not (Test-Skipped 'node')) {
        if (-not (Get-Command npm -ErrorAction SilentlyContinue)) { Add-Result 'node' 'SKIP' 'npm not found' }
        else {
            $mcp = Join-Path $work 'mcp-server'
            $bad = @()
            if ((Invoke-Logged 'npm-ci' $mcp { npm ci --no-audit --no-fund }) -ne 0) { $bad += 'npm ci' }
            if ($bad.Count -eq 0) {
                if ((Invoke-Logged 'typecheck' $mcp { npm run typecheck }) -ne 0) { $bad += 'typecheck' }
                if ((Invoke-Logged 'npm-audit' $mcp { npm audit --omit=dev --audit-level=high }) -ne 0) { $bad += 'npm audit (high or worse)' }
                if ((Invoke-Logged 'unit' $mcp { npm test }) -ne 0) { $bad += 'unit tests' }
                $env:CONTRACT_USE_FAKE = '1'; $env:CONTRACT_ALLOW_WRITES = '1'   # the fake only: both set in this process, restored below
                if ((Invoke-Logged 'contract' $mcp { npm run test:contract }) -ne 0) { $bad += 'contract tests' }
                $env:CONTRACT_USE_FAKE = $oldUse; $env:CONTRACT_ALLOW_WRITES = $oldWrites
                if ((Invoke-Logged 'build' $mcp { npm run build }) -ne 0) { $bad += 'build' }
            }
            if ($bad.Count -eq 0) { Add-Result 'node' 'PASS' 'npm ci, typecheck, audit, unit, contract (fake), build' }
            else { Add-Result 'node' 'FAIL' ($bad -join ', ') }
        }
    }

    # ---- addon type-check ----
    if (-not (Test-Skipped 'addon')) {
        $ntBin = Join-Path $env:ProgramFiles 'NinjaTrader 8\bin\NinjaTrader.Core.dll'
        if (-not (Test-Path -LiteralPath $ntBin)) { Add-Result 'addon' 'SKIP' 'NinjaTrader 8 DLLs not found on this PC' }
        else {
            $code = Invoke-Logged 'addon-typecheck' $work { powershell -NoProfile -ExecutionPolicy Bypass -File scripts/typecheck-addon.ps1 -Root $work }
            $line = (Get-Content -LiteralPath (Join-Path $logs 'addon-typecheck.log') | Select-String 'type-check:' | Select-Object -Last 1)
            if ($code -eq 0) { Add-Result 'addon' 'PASS' ($(if ($line) { $line.Line.Trim() } else { 'type-check ok' }) + ' (type-checked, not run in NinjaTrader)') }
            else { Add-Result 'addon' 'FAIL' 'AddOn type-check reported errors' }
        }
    }

    # ---- package + installer ----
    $zipDir = $null
    if (-not (Test-Skipped 'package')) {
        $bash = Get-Command bash -ErrorAction SilentlyContinue
        if (-not $bash) { Add-Result 'package' 'SKIP' 'bash not found (install Git for Windows)' }
        else {
            $code = Invoke-Logged 'package' $work { bash scripts/package-release.sh }
            $zip = Get-ChildItem -LiteralPath (Join-Path $work 'dist-release') -Filter *.zip -ErrorAction SilentlyContinue | Select-Object -First 1
            if ($code -ne 0 -or -not $zip) { Add-Result 'package' 'FAIL' 'release package build failed' }
            else {
                $want = ((Get-Content -LiteralPath ($zip.FullName + '.sha256') -Raw).Split(' ')[0]).ToUpperInvariant()
                $got = (Get-FileHash -LiteralPath $zip.FullName -Algorithm SHA256).Hash
                if ($want -ne $got) { Add-Result 'package' 'FAIL' 'zip checksum mismatch' }
                else {
                    $zipDir = Join-Path $work 'pkgx'
                    Expand-Archive -LiteralPath $zip.FullName -DestinationPath $zipDir
                    Add-Result 'package' 'PASS' ($zip.Name + ' built, checksum matches')
                }
            }
        }
    }
    if (-not (Test-Skipped 'installer')) {
        if (-not $zipDir) { Add-Result 'installer' 'SKIP' 'needs the package step to have passed' }
        else {
            $pkg = (Get-ChildItem -LiteralPath $zipDir -Directory | Select-Object -First 1).FullName
            $bad = @(); $ran = @()
            foreach ($shell in @(@{ Name = 'Windows PowerShell 5.1'; Exe = 'powershell.exe' }, @{ Name = 'PowerShell 7'; Exe = 'pwsh.exe' })) {
                $exe = Get-Command $shell.Exe -ErrorAction SilentlyContinue
                if (-not $exe) { Write-Host ("  " + $shell.Name + ' not installed: not run') -ForegroundColor Yellow; continue }
                $ran += $shell.Name
                $code = Invoke-Logged ('installer-' + ($shell.Exe -replace '\.exe', '')) $work { & $exe.Source -NoProfile -ExecutionPolicy Bypass -File scripts/test-installer.ps1 -Package $pkg }
                if ($code -ne 0) { $bad += $shell.Name }
            }
            if ($ran.Count -eq 0) { Add-Result 'installer' 'SKIP' 'no PowerShell host found' }
            elseif ($bad.Count -eq 0) { Add-Result 'installer' 'PASS' ('fake NinjaTrader folder, ' + ($ran -join ' + ')) }
            else { Add-Result 'installer' 'FAIL' ('failed on ' + ($bad -join ', ')) }
        }
    }

    # ---- secrets ----
    if (-not (Test-Skipped 'secrets')) {
        $gl = $Gitleaks
        if (-not $gl) { $gl = $env:NT8_GITLEAKS }
        if (-not $gl) { $cmd = Get-Command gitleaks -ErrorAction SilentlyContinue; if ($cmd) { $gl = $cmd.Source } }
        if (-not $gl -or -not (Test-Path -LiteralPath $gl)) { Add-Result 'secrets' 'SKIP' 'gitleaks.exe not found: pass -Gitleaks <path> (release 8.24.2, same as CI). A skipped secret scan is NOT a pass.' }
        else {
            $ver = (& $gl version 2>$null)
            & git -C $repo fetch --quiet origin '+refs/heads/*:refs/remotes/origin/*' 2>$null   # every branch, like CI
            $code = Invoke-Logged 'gitleaks' $repo { & $gl git --log-opts='--all' --redact --no-banner --config .gitleaks.toml . }
            if ($code -eq 0) { Add-Result 'secrets' 'PASS' ('gitleaks ' + $ver + ': no leaks in every commit of every branch') }
            else { Add-Result 'secrets' 'FAIL' ('gitleaks ' + $ver + ' reported findings (redacted): see ' + (Join-Path $logs 'gitleaks.log')) }
        }
    }
}
finally {
    $env:CONTRACT_USE_FAKE = $oldUse; $env:CONTRACT_ALLOW_WRITES = $oldWrites
    if ($Keep) { Write-Host ("Kept: " + $work) }
    else { & git -C $repo worktree remove --force $work *>$null; if (Test-Path -LiteralPath $work) { Write-Host ("Could not remove " + $work + "; delete it by hand (git worktree remove --force).") } }
}

Write-Host ''
Write-Host ("=== Summary for {0} ({1}) ===" -f $Ref, $short)
$results | Format-Table -AutoSize | Out-String | Write-Host
$failed = @($results | Where-Object { $_.Status -eq 'FAIL' })
$skipped = @($results | Where-Object { $_.Status -eq 'SKIP' })
if ($skipped.Count -gt 0) { Write-Host ("Skipped (not a pass): " + (($skipped | ForEach-Object { $_.Step }) -join ', ')) -ForegroundColor Yellow }
Write-Host ("Logs: " + $logs)
if ($failed.Count -gt 0) { Write-Host 'RESULT: FAIL' -ForegroundColor Red; exit 1 }
Write-Host 'RESULT: nothing failed' -ForegroundColor Green
exit 0
