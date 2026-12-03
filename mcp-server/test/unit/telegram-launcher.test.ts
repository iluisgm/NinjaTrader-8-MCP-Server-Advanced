import { execFileSync } from "node:child_process";
import { fileURLToPath } from "node:url";
import { expect, test } from "vitest";

// The launcher itself is never executed: parse it, extract its function definitions, and mock task APIs.
test.skipIf(process.platform !== "win32")("PowerShell 5.1 launcher parses and task install/remove are confined to owner mocks", () => {
  const path = fileURLToPath(new URL("../../../scripts/telegram-notifier.ps1", import.meta.url));
  const quote = (text: string) => `'${text.replaceAll("'", "''")}'`;
  const script = `
    $tokens = $null; $errors = $null
    $ast = [Management.Automation.Language.Parser]::ParseFile(${quote(path)}, [ref]$tokens, [ref]$errors)
    if ($errors.Count) { throw 'Launcher parse failed' }
    $ast.FindAll({param($n) $n -is [Management.Automation.Language.FunctionDefinitionAst]}, $true) | ForEach-Object { Invoke-Expression $_.Extent.Text }
    function Get-TelegramTaskOwner { return @{User='FAKE_USER';Id='FAKE_SID'} }
    $script:calls = @(); $script:exists = $false
    function Get-ScheduledTask { param($TaskName,$ErrorAction) if($script:exists) { return @{Description='NT8 Agent Bridge Telegram notifier (per-user, opt-in)'} } }
    function New-ScheduledTaskAction { param($Execute,$Argument,$WorkingDirectory) return @{Execute=$Execute;Arguments=$Argument;WorkingDirectory=$WorkingDirectory} }
    function New-ScheduledTaskTrigger { param([switch]$AtLogOn,$User) return @{User=$User} }
    function New-ScheduledTaskPrincipal { param($UserId,$LogonType,$RunLevel) return @{User=$UserId;Logon=$LogonType;Level=$RunLevel} }
    function New-ScheduledTaskSettingsSet { param($MultipleInstances,$RestartCount,$RestartInterval,$ExecutionTimeLimit,[switch]$StartWhenAvailable,[switch]$AllowStartIfOnBatteries,[switch]$DontStopIfGoingOnBatteries) return @{Restart=$RestartCount;Instances=$MultipleInstances} }
    function Register-ScheduledTask { param($TaskName,$Description,$Action,$Trigger,$Principal,$Settings,[switch]$Force) $script:calls += @{Name=$TaskName;Action=$Action;Principal=$Principal;Settings=$Settings};$script:exists=$true }
    function Unregister-ScheduledTask { param($TaskName,$Confirm) $script:calls += @{Removed=$TaskName} }
    Set-TelegramAutostart -Action Install -LauncherPath 'C:\\Fake Folder\\telegram-notifier.ps1' -WorkingDirectory 'C:\\Fake Folder' 6>$null
    Set-TelegramAutostart -Action Remove -LauncherPath 'C:\\Fake Folder\\telegram-notifier.ps1' -WorkingDirectory 'C:\\Fake Folder' 6>$null
    $script:calls | ConvertTo-Json -Depth 6 -Compress
  `;
  const calls = JSON.parse(execFileSync("powershell.exe", ["-NoProfile", "-NonInteractive", "-Command", script], { encoding: "utf8" }));
  expect(calls[0].Name).toBe("NT8AgentBridge-Telegram-FAKE_SID");
  expect(calls[0].Action.Arguments).toContain('-WindowStyle Hidden'); expect(calls[0].Action.Arguments).toContain('"C:\\Fake Folder\\telegram-notifier.ps1"');
  expect(calls[0].Principal).toEqual({ User: "FAKE_USER", Logon: "Interactive", Level: "Limited" });
  expect(calls[0].Settings).toEqual({ Restart: 3, Instances: "IgnoreNew" }); expect(calls[1].Removed).toBe(calls[0].Name);
});
