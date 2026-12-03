<#
.SYNOPSIS
  Calls the local Agent Bridge with its access key, without printing the key.

.EXAMPLE
  scripts\bridge-curl.ps1 GET /v1/status
  scripts\bridge-curl.ps1 GET "/v1/charts/c1/bars?count=5"
  scripts\bridge-curl.ps1 POST /v1/plans/check -Body '{"planId":"p_0001"}'
#>
param(
    [Parameter(Mandatory = $true, Position = 0)][string]$Method,
    [Parameter(Mandatory = $true, Position = 1)][string]$Path,
    [string]$Body
)

Set-StrictMode -Version 2.0
$ErrorActionPreference = 'Stop'

$dataDir = if ($env:NT8BRIDGE_DIR) { $env:NT8BRIDGE_DIR } else { Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'NT8AgentBridge' }
$sessionFile = Join-Path $dataDir 'session.json'
if (-not (Test-Path -LiteralPath $sessionFile)) {
    Write-Host "No session file at $sessionFile. Is NinjaTrader running with the Agent Bridge AddOn?"
    exit 1
}
$s = Get-Content -LiteralPath $sessionFile -Raw | ConvertFrom-Json

# The key goes to curl through a temporary header file (not the command line), and is never printed.
$headerFile = [System.IO.Path]::GetTempFileName()
try {
    Set-Content -LiteralPath $headerFile -Value ("Authorization: Bearer " + $s.token) -NoNewline -Encoding ascii
    # $IsLinux/$IsMacOS exist only in PowerShell 6+; reading them on Windows PowerShell 5.1 fails under StrictMode.
    $curl = if ((Test-Path Variable:IsLinux) -and ($IsLinux -or $IsMacOS)) { 'curl' } else { 'curl.exe' }
    $curlArgs = @('-s', '-X', $Method, '-H', "@$headerFile")
    if ($Body) { $curlArgs += @('-H', 'Content-Type: application/json', '--data-binary', $Body) }
    $curlArgs += ("http://127.0.0.1:" + $s.port + $Path)
    & $curl @curlArgs
    Write-Host ''
}
finally {
    Remove-Item -LiteralPath $headerFile -Force -ErrorAction SilentlyContinue
}
