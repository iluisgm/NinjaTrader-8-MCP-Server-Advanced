# Type-checks the AddOn, the chart helper and the core against the NinjaTrader DLLs on this PC.
# Nothing is installed and NinjaTrader is not started: this only proves the C# compiles against NinjaTrader's
# signatures (the shipped DLLs have stripped IL, so behaviour is only proven inside NinjaTrader).
#
# Usage:  powershell -ExecutionPolicy Bypass -File scripts\typecheck-addon.ps1 [-Root <repo or worktree root>]
# Exit:   0 = no errors · 1 = compile errors (listed) · 2 = a NinjaTrader DLL was not found
param([string]$Root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path)

$ErrorActionPreference = 'Stop'
$ntBin = Join-Path ${env:ProgramFiles} 'NinjaTrader 8\bin'
# The real Documents folder (it may be redirected), never %USERPROFILE%\Documents (SESSIONS 2026-09-29 xi).
$custom = Join-Path ([Environment]::GetFolderPath('MyDocuments')) 'NinjaTrader 8\bin\Custom\NinjaTrader.Custom.dll'
$refs = @(
    @{ Name = 'NinjaTrader.Core'; Path = (Join-Path $ntBin 'NinjaTrader.Core.dll') },
    @{ Name = 'NinjaTrader.Gui'; Path = (Join-Path $ntBin 'NinjaTrader.Gui.dll') },
    @{ Name = 'NinjaTrader.Custom'; Path = $custom },
    @{ Name = 'SharpDX'; Path = (Join-Path $ntBin 'SharpDX.dll') },
    @{ Name = 'SharpDX.Direct2D1'; Path = (Join-Path $ntBin 'SharpDX.Direct2D1.dll') }
)
foreach ($r in $refs) {
    if (-not (Test-Path $r.Path)) { Write-Host "type-check: missing $($r.Path)"; exit 2 }
}

$work = Join-Path ([IO.Path]::GetTempPath()) ('nt8bridge-typecheck-' + [Guid]::NewGuid().ToString('N').Substring(0, 8))
New-Item -ItemType Directory -Path $work | Out-Null
$refXml = ($refs | ForEach-Object { "    <Reference Include=""$($_.Name)""><HintPath>$($_.Path)</HintPath></Reference>" }) -join "`n"
$csproj = @"
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net48</TargetFramework>
    <LangVersion>7.3</LangVersion>
    <OutputType>Library</OutputType>
    <UseWPF>true</UseWPF>
    <EnableDefaultCompileItems>false</EnableDefaultCompileItems>
    <NoWarn>CS0436;CS1591;CS0618</NoWarn>
    <AssemblyName>TypeCheck</AssemblyName>
  </PropertyGroup>
  <ItemGroup>
    <Compile Include="$Root\addon\AddOns\AgentBridge\*.cs" />
    <Compile Include="$Root\addon\Indicators\AgentBridgeHelper.cs" />
    <Compile Include="$Root\core\src\**\*.cs" />
$refXml
    <Reference Include="System.Net.Http" />
    <Reference Include="System.Xml.Linq" />
    <Reference Include="System.ComponentModel.DataAnnotations" />
  </ItemGroup>
</Project>
"@
$proj = Join-Path $work 'tc.csproj'
Set-Content -Path $proj -Value $csproj -Encoding UTF8

$out = & dotnet build $proj -nologo -v q 2>&1
$code = $LASTEXITCODE
$errors = @($out | Where-Object { $_ -match ': error ' } | Sort-Object -Unique)
$warnings = @($out | Where-Object { $_ -match ': warning ' } | Sort-Object -Unique)
$errors | ForEach-Object { Write-Host $_ }
Write-Host ("type-check: {0} error(s), {1} warning(s) ({2})" -f $errors.Count, $warnings.Count, $Root)
Remove-Item -Recurse -Force $work -ErrorAction SilentlyContinue
if ($code -ne 0 -or $errors.Count -gt 0) { exit 1 }
exit 0
