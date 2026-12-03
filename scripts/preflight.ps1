# Owner-authorized C2 only: standalone net48 probes, not an installer or a real bridge client.
param([string]$NodePath)
Set-StrictMode -Version 2.0
$ErrorActionPreference = 'Stop'
if ([Environment]::OSVersion.Platform -ne [PlatformID]::Win32NT) { throw 'C2 requires Windows and .NET Framework 4.8.' }
if (-not $NodePath) { $NodePath = (Get-Command node.exe -CommandType Application -ErrorAction Stop | Select-Object -First 1).Path }
if (-not [IO.Path]::IsPathRooted($NodePath) -or -not (Test-Path -LiteralPath $NodePath -PathType Leaf) -or [IO.Path]::GetExtension($NodePath) -ne '.exe') { throw 'Choose an absolute native Node executable.' }
$project = Join-Path $PSScriptRoot 'preflight/Preflight.csproj'
& dotnet build $project -c Release --nologo -v quiet
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
# Run the exe directly: dotnet would not test the .NET Framework runtime.
& (Join-Path $PSScriptRoot 'preflight/bin/Release/net48/Preflight.exe') $NodePath
exit $LASTEXITCODE
