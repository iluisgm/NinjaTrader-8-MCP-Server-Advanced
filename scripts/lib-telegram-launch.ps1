# No process launch or NinjaTrader access. This only writes an optional private discovery hint.
function Write-TelegramLaunchFile {
    [CmdletBinding(DefaultParameterSetName = 'Source')]
    param(
        [Parameter(Mandatory = $true)][string]$DataDirectory,
        [Parameter(Mandatory = $true, ParameterSetName = 'Source')][string]$Repository,
        [Parameter(Mandatory = $true, ParameterSetName = 'Release')][string]$InstalledMain
    )
    if (-not [IO.Path]::IsPathRooted($DataDirectory)) { throw 'Telegram data folder must be absolute.' }
    $data = [IO.Path]::GetFullPath($DataDirectory)
    if ($PSCmdlet.ParameterSetName -eq 'Source') {
        $repo = [IO.Path]::GetFullPath($Repository)
        if (-not (Test-Path -LiteralPath (Join-Path $repo '.git'))) { Write-Host 'Telegram source hint skipped outside a Git checkout.'; return $false }
        $main = Join-Path $repo 'mcp-server/dist/telegram/main.js'
    } else {
        $main = [IO.Path]::GetFullPath($InstalledMain)
        $expected = [IO.Path]::GetFullPath((Join-Path $data 'app/mcp-server/dist/telegram/main.js'))
        if (-not $main.Equals($expected, [StringComparison]::OrdinalIgnoreCase)) { throw 'Release Telegram hint must point to the stable installed app.' }
    }
    if (-not (Test-Path -LiteralPath $main -PathType Leaf)) { Write-Host 'Build the notifier: cd mcp-server; npm ci; npm run build'; return $false }
    New-Item -ItemType Directory -Path $data -Force | Out-Null
    $target = Join-Path $data 'telegram-launch.json'
    $tempFile = $target + '.' + [Guid]::NewGuid().ToString('N') + '.tmp'
    try {
        [IO.File]::WriteAllText($tempFile, (([ordered]@{ main = [IO.Path]::GetFullPath($main) } | ConvertTo-Json -Compress) + "`n"), [Text.UTF8Encoding]::new($false))
        if (Test-Path -LiteralPath $target) { [IO.File]::Replace($tempFile, $target, [NullString]::Value) } else { [IO.File]::Move($tempFile, $target) }
    } finally { if (Test-Path -LiteralPath $tempFile) { Remove-Item -LiteralPath $tempFile -Force } }
    Write-Host 'Telegram program discovery hint saved. Telegram remains opt-in in the window.'
    return $true
}
