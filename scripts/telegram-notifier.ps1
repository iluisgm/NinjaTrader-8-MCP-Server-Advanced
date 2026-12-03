# Owner-run only. Development tests extract the functions and mock every scheduled-task mutation.
[CmdletBinding(DefaultParameterSetName = 'Help')]
param(
    [Parameter(ParameterSetName = 'Setup', Mandatory = $true)][switch]$Setup,
    [Parameter(ParameterSetName = 'Run', Mandatory = $true)][switch]$Run,
    [Parameter(ParameterSetName = 'Doctor', Mandatory = $true)][switch]$Doctor,
    [Parameter(ParameterSetName = 'Autostart', Mandatory = $true)][ValidateSet('Install', 'Remove')][string]$Autostart,
    [Parameter(ParameterSetName = 'Run', DontShow = $true)][switch]$Scheduled
)
$ErrorActionPreference = 'Stop'

function Get-TelegramTaskOwner {
    $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
    return @{ User = $identity.Name; Id = $identity.User.Value }
}

function Set-TelegramAutostart {
    param([string]$Action, [string]$LauncherPath, [string]$WorkingDirectory)
    $owner = Get-TelegramTaskOwner
    $name = 'NT8AgentBridge-Telegram-' + $owner.Id
    $description = 'NT8 Agent Bridge Telegram notifier (per-user, opt-in)'
    $existing = Get-ScheduledTask -TaskName $name -ErrorAction SilentlyContinue
    if ($existing -and $existing.Description -ne $description) { throw 'Refusing to replace or remove an unrelated scheduled task.' }
    if ($Action -eq 'Remove') {
        Write-Host ('Remove only scheduled task: ' + $name)
        if ($existing) { Unregister-ScheduledTask -TaskName $name -Confirm:$false }
        return
    }
    $powershell = (Get-Command powershell.exe -ErrorAction Stop).Source
    $arguments = '-NoProfile -NonInteractive -WindowStyle Hidden -ExecutionPolicy Bypass -File "' + $LauncherPath + '" -Run -Scheduled'
    Write-Host ('Install per-user logon task: ' + $name)
    Write-Host ('Hidden command: ' + $powershell + ' ' + $arguments)
    Write-Host 'The task uses this Windows user and the user environment; set NT8_TELEGRAM_TOKEN there or save it through setup.'
    $taskAction = New-ScheduledTaskAction -Execute $powershell -Argument $arguments -WorkingDirectory $WorkingDirectory
    $trigger = New-ScheduledTaskTrigger -AtLogOn -User $owner.User
    $principal = New-ScheduledTaskPrincipal -UserId $owner.User -LogonType Interactive -RunLevel Limited
    $settings = New-ScheduledTaskSettingsSet -MultipleInstances IgnoreNew -RestartCount 3 -RestartInterval (New-TimeSpan -Minutes 1) `
        -ExecutionTimeLimit ([TimeSpan]::Zero) -StartWhenAvailable -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries
    Register-ScheduledTask -TaskName $name -Description $description -Action $taskAction -Trigger $trigger -Principal $principal -Settings $settings -Force | Out-Null
}

function Get-TelegramDataDirectory {
    param([string]$Repository)
    $configured = $env:NT8BRIDGE_DIR
    if ([string]::IsNullOrWhiteSpace($configured)) {
        if ([string]::IsNullOrWhiteSpace($env:LOCALAPPDATA)) { throw 'Set NT8BRIDGE_DIR or LOCALAPPDATA to a private data folder.' }
        $configured = Join-Path $env:LOCALAPPDATA 'NT8AgentBridge'
    }
    if (-not [IO.Path]::IsPathRooted($configured)) { throw 'The data folder must be absolute.' }
    $data = [IO.Path]::GetFullPath($configured)
    $repo = [IO.Path]::GetFullPath($Repository).TrimEnd('\', '/')
    if ($data.Equals($repo, [StringComparison]::OrdinalIgnoreCase) -or $data.StartsWith($repo + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
        throw 'Telegram data must stay outside the repository.'
    }
    return $data
}

$repoRoot = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).Path
$main = Join-Path $repoRoot 'mcp-server\dist\telegram\main.js'
if ($PSCmdlet.ParameterSetName -eq 'Help') {
    Write-Host 'Usage: telegram-notifier.ps1 -Setup | -Run | -Doctor | -Autostart Install|Remove'
    Write-Host 'Optional notifications, fill pictures, fixed phone commands and read-only Claude subscription chat. AI starts off. Owner-run; requires Node 20+ and npm run build in mcp-server.'
    return
}
if ($Autostart -eq 'Remove') { Set-TelegramAutostart -Action Remove -LauncherPath $PSCommandPath -WorkingDirectory $repoRoot; return }
if (-not (Test-Path -LiteralPath $main)) { throw 'Build the notifier first: cd mcp-server; npm ci; npm run build' }
$node = (Get-Command node.exe -ErrorAction Stop).Source
if ($Autostart) { Set-TelegramAutostart -Action $Autostart -LauncherPath $PSCommandPath -WorkingDirectory $repoRoot; return }
$command = 'run'
if ($Setup) { $command = 'setup' }
if ($Doctor) { $command = 'doctor' }
Write-Host ('Run: ' + $node + ' "' + $main + '" ' + $command)
if ($Scheduled) {
    $data = Get-TelegramDataDirectory -Repository $repoRoot
    New-Item -ItemType Directory -Path $data -Force | Out-Null
    $process = Start-Process -FilePath $node -ArgumentList @(('"' + $main + '"'), 'run') -WorkingDirectory $repoRoot `
        -WindowStyle Hidden -Wait -PassThru -RedirectStandardOutput (Join-Path $data 'telegram.stdout.log') -RedirectStandardError (Join-Path $data 'telegram.stderr.log')
    exit $process.ExitCode
}
& $node $main $command
exit $LASTEXITCODE
