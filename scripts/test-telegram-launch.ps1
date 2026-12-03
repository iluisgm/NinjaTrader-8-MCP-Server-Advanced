# Pure temporary-file tests. Does not invoke either installer, NinjaTrader, Node or any bridge tool.
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'lib-telegram-launch.ps1')
$fixtureRoot = Join-Path ([IO.Path]::GetTempPath()) ('nt8-launch-test-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $fixtureRoot | Out-Null
function Assert-Launch([bool]$Passed, [string]$Name) { if (-not $Passed) { throw ('Launch-file test failed: ' + $Name) }; Write-Host ('PASS: ' + $Name) }
try {
    $repo = Join-Path $fixtureRoot 'checkout'
    $data = Join-Path $fixtureRoot 'private'
    New-Item -ItemType Directory -Path (Join-Path $repo '.git') -Force | Out-Null
    Assert-Launch (-not (Write-TelegramLaunchFile -DataDirectory $data -Repository $repo)) 'Unbuilt checkout does not write'
    Assert-Launch (-not (Test-Path -LiteralPath (Join-Path $data 'telegram-launch.json'))) 'Unbuilt checkout leaves no hint'
    $main = Join-Path $repo 'mcp-server/dist/telegram/main.js'
    New-Item -ItemType Directory -Path (Split-Path $main) -Force | Out-Null
    [IO.File]::WriteAllText($main, '// fake test file, never executed')
    Assert-Launch (Write-TelegramLaunchFile -DataDirectory $data -Repository $repo) 'Built Git checkout writes'
    $hint = Join-Path $data 'telegram-launch.json'
    Assert-Launch (((Get-Content -LiteralPath $hint -Raw | ConvertFrom-Json).main) -eq [IO.Path]::GetFullPath($main)) 'Source path is absolute'
    Remove-Item -LiteralPath $hint -Force
    $package = Join-Path $fixtureRoot 'extracted'
    New-Item -ItemType Directory -Path (Join-Path $package 'mcp-server/dist/telegram') -Force | Out-Null
    Copy-Item -LiteralPath $main -Destination (Join-Path $package 'mcp-server/dist/telegram/main.js')
    Assert-Launch (-not (Write-TelegramLaunchFile -DataDirectory $data -Repository $package)) 'Extracted package never records extraction path'
    Assert-Launch (-not (Test-Path -LiteralPath $hint)) 'No extraction hint'
    $stable = Join-Path $data 'app/mcp-server/dist/telegram/main.js'
    New-Item -ItemType Directory -Path (Split-Path $stable) -Force | Out-Null
    Copy-Item -LiteralPath $main -Destination $stable
    Assert-Launch (Write-TelegramLaunchFile -DataDirectory $data -InstalledMain $stable) 'Release uses stable app'
    Assert-Launch (((Get-Content -LiteralPath $hint -Raw | ConvertFrom-Json).main) -eq [IO.Path]::GetFullPath($stable)) 'Release path is stable'
    Assert-Launch (Write-TelegramLaunchFile -DataDirectory $data -InstalledMain $stable) 'Replacement is supported'
    $rejected = $false
    try { [void](Write-TelegramLaunchFile -DataDirectory $data -InstalledMain $main) } catch { $rejected = $true }
    Assert-Launch $rejected 'Release refuses a checkout or extraction path'
    Write-Host 'All Telegram launch-file tests passed.'
} finally {
    $resolved = [IO.Path]::GetFullPath($fixtureRoot)
    $temporary = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\', '/') + [IO.Path]::DirectorySeparatorChar
    if (-not $resolved.StartsWith($temporary, [StringComparison]::OrdinalIgnoreCase) -or -not (Split-Path $resolved -Leaf).StartsWith('nt8-launch-test-')) { throw 'Unsafe fixture cleanup refused.' }
    Remove-Item -LiteralPath $resolved -Recurse -Force
}
