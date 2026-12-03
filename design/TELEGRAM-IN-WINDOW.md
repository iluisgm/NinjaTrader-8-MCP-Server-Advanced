# Telegram inside the Agent Bridge window — plan (revision 1, 2026-10-19)

> Implementation note (2026-10-19): W0–W4 are prepared in stacked review PRs #30–#34; nothing is installed or live-accepted. W5 is owner-only and pending. The historical §13 pasted prompt remains document content; Luis's chat request for the complete window controls governs scope, without merge/install authorization. The protected workflow was left unchanged: the new launch-helper tests run through the existing installer matrix. Current behavior/limitations are documented in `docs/TELEGRAM.md` and `design/PENDING-TESTS.md`.


**Original design status: DRAFT; the implementation note above supersedes its former unbuilt status.** Written by Claude (design session) to be handed to ChatGPT/Codex for the build,
the same way `TELEGRAM-PLAN.md` was. Every C# line this plan asks for will be **type-checked, not run** until Luis installs it and runs
the probes of §10. Facts about existing code carry a `file:line` and are marked **verified** (read in this repo, or run, on 2026-10-19)
or **inferred** (a name, a signature, or how NinjaTrader behaves). Where code and this plan disagree, the code wins: stop and write it
under "Plan issues" in the PR.

---

## 0. What Luis wants, in his words (summarized)

- "I don't want to run another software besides the MCP server." / "I will not run that by console or terminal."
- Telegram on/off, status and every setting must live **in the NinjaTrader Agent Bridge window**, where he already sets everything else.
- Three pieces may exist behind the scenes (NinjaTrader's Agent Bridge, the MCP server, the Telegram notifier) as long as he only ever
  sees **one window** and never starts, stops or configures a separate program by hand.
- ChatGPT's first Telegram plan had wrong assumptions about the real code; this plan must not (§11).

## 1. The shape of the solution

```
 ChatGPT / Claude ──starts──> MCP server (Node, stdio, no window)  ──HTTP 127.0.0.1──┐
                                                                                     v
 NinjaTrader ─ AddOn "Agent Bridge" = bridge + THE WINDOW (new "Telegram" tab) ◄─────┘
                    │  starts / stops / watches (hidden, no console window)
                    v
          Telegram notifier (Node child process of NinjaTrader) ──HTTPS──> Telegram
                    └─ reads the bridge through the same 14 routes as today (TELEGRAM-PLAN §5; unchanged)
```

- **The window is the only control surface.** The new tab is built like the existing Settings tab (`TradeSettingsPane.cs`).
- **The notifier stays a separate process on purpose** (a Telegram failure must not be able to touch NinjaTrader or the order path;
  D-072 isolation). What changes is **who starts it: NinjaTrader's AddOn does, not Luis.** The AddOn owns it exactly like it owns the
  bridge host, so closing the window does not stop Telegram, and closing NinjaTrader does.
- **Why not inside the MCP server:** each MCP server instance is started by a chat client, has no window, and exists only while that
  client is connected. Two clients means two instances. (Verified: `~/.claude.json` starts `node …\mcp-server\dist\index.js` per client.)
- **Why not rewrite Telegram in C#:** it would duplicate the tested Node notifier (1,282 MCP tests, 84 contracts) in an environment where
  nothing compiles or runs here. Rejected.
- **No new order path.** No new bridge route, no new MCP tool, `OrderGateway.cs` and every trade/plan handler untouched (§5).

## 2. Facts about the existing code

### 2.1 Verified (read in the repo on 2026-10-19 unless noted)

| # | Fact | Where |
|---|---|---|
| F1 | One bridge host per process; started when the AddOn instance reaches `Active`, stopped at `Terminated`; statics (`host`, `hostOwner`) are per assembly, so after an F5 recompile old and new assemblies overlap briefly. | `addon/AddOns/AgentBridge/AgentBridgeAddOn.cs:16-18, 36-44, 111-143` |
| F2 | The host retries binding its port (`BindAttempts = 10`, 500 ms) instead of failing at once. Same pattern needed for the notifier lock. | `BridgeHost.cs:24-25, 254-281` |
| F3 | The window is `BridgeWindow : NTWindow, IWorkspacePersistence`; tabs are the string array `TabNames` and **panes are matched to it by index** (`panes.Add` order must equal `TabNames` order). Workspace save/restore stores the tab **name**, so adding a tab is safe for old workspaces. | `BridgeWindow.cs:118, 257-267, 302-313, 1256-1275` |
| F4 | A settings tab is a small class with a `Pane` and `Refresh()`, window-only ("no route changes these values, and the agent cannot ask for it"). | `TradeSettingsPane.cs:11-17, 30, 132, 137` |
| F5 | The window is opened with `new BridgeWindow().Show()` on `Globals.RandomDispatcher`; it reads the host through `AgentBridgeAddOn.CurrentHost`. | `AgentBridgeAddOn.cs:25, 106-109`; `TradeSettingsPane.cs:172-176` |
| F6 | The data folder is `NT8BRIDGE_DIR`, else `%LOCALAPPDATA%\NT8AgentBridge` (C#). Node's `privateDirectory()` resolves the same variables and **refuses a folder inside the repo checkout** (`../../../` of `dist/telegram`). | `core/src/Config/DataDir.cs`; `mcp-server/src/telegram/bridge-port.ts:15-27` |
| F7 | The notifier CLI accepts exactly one argument, `setup`, `doctor` or `run`, and handles only SIGINT/SIGTERM. A child started by .NET cannot be sent either on Windows. | `mcp-server/src/telegram/main.ts:57-66` |
| F8 | `run` takes an exclusive lock (`telegram.lock`: pid + nonce, stale only if the pid is dead); `setup` takes the same lock. | `lock.ts:8-29`; `setup.ts:56-58` |
| F9 | Setup's capture logic (`enrollmentMessage`: code, `/start` or `/here`, private/group/topic rules) and its order (test message **before** `saveConfig`) are reusable pure/near-pure code. | `setup.ts:36-48, 133-134` |
| F10 | The config is a strict zod schema (`z.strictObject`, unknown fields rejected). `botToken` is optional; `tokenFor` prefers env `NT8_TELEGRAM_TOKEN`, else `botToken`. Writes are atomic. | `config.ts:10, 14, 40-44, 45-57` |
| F11 | Permanent Telegram errors (4xx except 429) set `disabled = true` and the process **keeps running**, printing "run doctor". A managed supervisor therefore cannot see them unless the notifier reports them. | `sender.ts:127-129` |
| F12 | The restart/bridge-identity handling already exists in the notifier (session identity compare, cursor refresh). The window does not re-implement it. | `events.ts:14-46` |
| F13 | The route allow-list is pinned by an independent literal in the tests: 14 method/path pairs. This plan adds none. | `mcp-server/test/unit/telegram-safety.test.ts:10-17` |
| F14 | The release zip copies **all** of `mcp-server/dist/**` (Telegram JS included) but only `install-addon.ps1`, `bridge-curl.ps1` and `docs/INSTALL.md` from scripts/docs; the launcher script and `docs/TELEGRAM.md` are not shipped. | `scripts/package-release.sh:26, 36, 39` |
| F15 | `install-addon.ps1 -Live -Wait` installs while NinjaTrader runs, warns if a plan is armed or held (the recompile disarms), refuses (exit 3) if a plan is triggered, backs up first. | `scripts/install-addon.ps1` header |
| F16 | `typecheck-addon.ps1` compiles the AddOn with `LangVersion 7.3` against NinjaTrader's DLLs (`Core`, `Gui`, `Custom`, `SharpDX`) plus `System.Net.Http`, `System.Xml.Linq`, `System.ComponentModel.DataAnnotations` and WPF. It installs nothing. | `scripts/typecheck-addon.ps1:12-60` |
| F17 | **NinjaTrader's own project references** (`bin\Custom\NinjaTrader.Custom.csproj`, read 2026-10-19, outside the repo): `System`, `System.Core`, `System.Net.Http`, `System.Web.Extensions`, `System.Windows.Forms`, `System.Xaml`, `System.Xml`, `System.Xml.Linq`, `Microsoft.CSharp`, WPF assemblies. **There is no `System.Security`**, so `ProtectedData` (DPAPI) is not available without editing a protected file. | NT file; RULE 4 forbids editing it |
| F18 | The only existing `Process.Start` in the AddOn is the "open folder" button; there is no child-process code yet. | `BridgeWindow.cs:1209` |
| F19 | `installed.json` in the data folder records a release install of **0.3.0 from 2026-09-28** with the MCP server at `<data>\app\mcp-server\dist\index.js`. That copy has **no `dist\telegram`**. Luis's Claude Code MCP entry instead points at the **repo's** `mcp-server\dist\index.js`. Both bridges report `0.3.0`, so the version number cannot tell them apart. | data folder; `~/.claude.json` (read only the `nt8` entry) |
| F20 | This PC: Node `v26.3.0` at `C:\Program Files\nodejs\node.exe`. CI uses Node 22. Telegram has never been set up on this PC (no `telegram*` files in the data folder). | run 2026-10-19 |
| F22 | **The bridge listens on a raw `TcpListener` on a fixed port** (`LoopbackHttpServer.cs:31, 53`; default `47651`, `BridgeConfig.cs:18`). Its `Stop()` closes the listener and waits up to 2 s for the accept loop. On .NET Framework (NinjaTrader's runtime) socket handles are, to my knowledge, **inheritable**, and `Process.Start` with redirected stdio inherits inheritable handles: a child could keep the old listening socket open after `Stop()`. **Inferred, not run, and CI cannot test it** (the core job runs on `ubuntu-latest` and the test project targets only `net8.0`, where sockets are not inheritable). | `ci.yml:17-21`; `AgentBridge.Core.Tests.csproj:3` |
| F23 | `test-installer.ps1 -Package <extracted release folder>` tests `install.ps1` only, against a fake NinjaTrader folder; CI builds the zip, extracts it and passes that folder. It does not exercise `install-addon.ps1`'s checkout path. | `scripts/test-installer.ps1:1-14`; `ci.yml:118-126` |
| F24 | `SwitchRow` is `private static` in `BridgeWindow` (`BridgeWindow.cs:500`); a separate pane class cannot call it. `TradeSettingsPane` builds its own row from `PillToggle` (`internal`, `BridgeWindowStyle.cs:159`). | `TradeSettingsPane.cs:33-46` |
| F25 | The Claude CLI spawn uses `windowsHide: true` (`ai/claude.ts:53`); the observer MCP child goes through the MCP SDK's stdio transport (`ai/observer.ts:42`; its console behavior is not checked). | read |
| F21 | CI jobs on `main` (all green at `76507f4`): C# core (net48 + net8.0, warnings are errors), MCP server (typecheck, unit, contract vs fake, build, audit), release package, installer on PowerShell 7 and 5.1, secret scan of the whole history. | `.github/workflows/ci.yml`; run on `76507f4` |

### 2.2 Inferred or unknown (each needs an owner probe, §10)

- How NinjaTrader's PATH looks to the AddOn: `node.exe` may not be found even though Luis's terminal finds it. (P-TW2)
- That `Process.Start` with redirected pipes, and a Job Object via P/Invoke, work inside NinjaTrader's process. (P-TW4/5)
- That the AddOn's `Terminated` callback may return quickly and the child still shuts down; what NinjaTrader does with children at exit. (P-TW5/6)
- NinjaTrader's own compiler language version; this plan assumes C# 7.3 as `typecheck-addon.ps1` does (**no C# 8+ syntax**).
- `Microsoft.Win32.OpenFileDialog` is in `PresentationFramework` (referenced by F17); not run here.
- Exact `sender.ts`/`notifier.ts` hook points for the new status/exit codes (§4.4) are read, not yet exercised.
- In the **release layout** the repo guard (`bridge-port.ts:23-25`) computes its root as `<data>\app` (three levels above `dist\telegram`), and the data folder is that
  folder's parent, so by reading it is allowed; a data folder set **inside** `app\` would be refused. Read, not run: W0 adds a test that builds that layout in a temp folder (TGW-0.9).

## 3. Decisions this plan locks (Luis may override any; defaults in §12)

1. **One owner of the notifier process: the AddOn** (`TelegramHost`, started and stopped from `StartHost`/`StopHost`). Not the window.
2. **One validator and one writer of `telegram.json`: Node.** C# never writes it and never parses its schema. The window talks to Node
   through short **machine-mode commands** (JSON over stdio, §4.3) and reads a small **status file** (§4.2).
3. **Everything testable without NinjaTrader lives in `core/src/Telegram/`** (pure C#, CI-tested on net48 + net8.0). The AddOn keeps
   only thin WPF and `Process` code.
4. **The same JSON fixtures** under `shared/fixtures/telegram/` are read by the TypeScript tests and the C# tests, so the two sides
   cannot drift (the failure class of ChatGPT's R2/R3).
5. **Stop = stdin.** The notifier shuts down gracefully when stdin delivers `stop` or reaches **EOF**. EOF also happens when NinjaTrader
   crashes, so a dead NinjaTrader cannot leave a notifier behind. A **Job Object** (kill-on-close) is a second layer for the child's own
   children (the Claude CLI, the observer MCP child). Hard kill is the last resort.
6. **The token never reaches the AddOn's logs, the status file, any route, any command line.** It travels over stdin only, is stored
   by Node in the private `telegram.json` (the option the guide already documents), and is never displayed back.
7. **No new reference assemblies** and no edit of any NinjaTrader file (F17, RULE 4). DPAPI is out of scope; see §12 Q4.
8. **Telegram defaults to OFF** after install. Turning it on is Luis's click.
9. **Foreign instances are never killed** (a terminal-run or scheduled-task notifier): the window shows it and says how to stop it.
10. **All window UI ships in one C# install** (W2+W3 merged before the single install, §8) so NinjaTrader recompiles — and plans
    disarm — **once**.

## 4. Design

### 4.1 Process model

- `TelegramHost` (AddOn, `internal static`) owns at most one child per assembly. `AgentBridgeAddOn.StartHost` calls
  `TelegramHost.StartIfEnabled(host)` **after** the host exists (the notifier's data folder is resolved by `TelegramHost` itself with `DataDir.Resolve()` on the worker thread, never read from `host.Dir`, which stays null until the bridge's own `Task.Run` reaches it — found by P-TW2 on 2026-10-19), fire-and-forget on the thread pool with a 5-second delay (the bridge
  needs to be listening; the notifier also has its own outage backoff). `StopHost` calls `TelegramHost.Stop()` **before**
  `h.Stop()`; `Stop()` only signals and returns within ~300 ms: a background thread waits for exit (**1 s** when the bridge is stopping, **8 s** when Luis presses OFF), then kills.
  Never block NinjaTrader's thread (a managed notifier abandons its in-flight long poll on stop and exits within about 0.5 s after its own drain; terminal `run` still waits for the read timeout, `TELEGRAM.md`).
- **F5 overlap:** the new assembly's host may start while the old child still holds the lock. `StartIfEnabled` retries the child's
  lock-held exit (code 13) up to 10 times, 1 s apart (the `BindAttempts` pattern, F2), then reports **Busy: another Telegram instance
  is running** and stops trying.
- Child launch: absolute `node.exe`, `UseShellExecute = false`, `CreateNoWindow = true`, redirected stdin/stdout/stderr (UTF-8),
  arguments `"<main.js>" run --managed`, environment `NT8BRIDGE_DIR = host.Dir` set explicitly (F6) and `NODE_OPTIONS` removed.
  **Do not** set `NT8_TELEGRAM_TOKEN`. stdout and stderr are read asynchronously (a full pipe would block the child), redacted,
  kept in a 200-line in-memory ring, never written to `ActivityLog`, never forwarded as message text.
- **Do not let the bridge port stay held after the bridge stops (F22) — this is the one way Telegram could break your MCP.** Three layers, none of them proven here:
  1. **`StopHost` path = short grace.** When the bridge itself is stopping (F5 recompile, NinjaTrader exit) `TelegramHost.Stop()` sends `stop`, waits at most **1 s** on a
     background thread, then **kills the child and the Job**. The 8 s graceful drain applies only when Luis presses OFF (the bridge keeps running then). The old child can therefore
     hold an inherited listener for ≈1 s, far below the new bridge's 5 s bind retry (`BindAttempts` 10 × 500 ms, F2). Losing queued notifications at F5 is accepted (`TELEGRAM.md`).
  2. **Order:** `TelegramHost.Stop()` is called **before** `h.Stop()` in `StopHost` so the child is already going down while the listener closes.
  3. **Evidence, not assumption (P-TW6):** after F5 with Telegram ON the bridge log line `listening on 127.0.0.1:<port> (attempt N)` (`BridgeHost.cs:265`) must show **attempt 1 or 2**,
     and an MCP call must answer at once. Attempt ≥ 6, or a failed bind, means the child inherited the listener: Luis switches Telegram OFF, keeps it OFF, and a follow-up
     (**W6, contingency, not in this plan's default scope**) clears the inherit flag on the listener (a narrow `core/src/Http/LoopbackHttpServer.cs` edit with a Windows guard) or starts
     the child with an explicit handle list. Do **not** pre-emptively edit the bridge's request path for this; it is the hot path of every MCP call.
  The same applies to `RunMachine` children (short-lived): setup is run with the bridge idle.
- Job Object: P/Invoke `CreateJobObject`, `SetInformationJobObject` (`JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE`), `AssignProcessToJobObject`.
  **Inferred, not run.** If assignment fails, log one line and rely on stdin EOF.
- **Restart policy** (pure code in core): unexpected exit → backoff 5 s, 15 s, 60 s, 300 s; five unexpected exits within 10 minutes →
  **Stopped: needs your attention** until Luis presses Start. Permanent exit codes (§4.4) never restart.
- The window never starts or stops anything itself; it calls `TelegramHost` and renders `TelegramHost.Snapshot` (state, reason,
  status-file fields). Every owner action writes one `ActivityLog.Add("BRIDGE", …)` line without IDs or secrets.

### 4.2 Files (all in the data folder, never in the repo)

| File | Owner | Content |
|---|---|---|
| `telegram.json` | Node only | the existing strict config (F10), including `botToken` when saved |
| `telegram-window.json` | AddOn only | `{ "version": 1, "enabled": false, "nodePath": null, "notifierPath": null }`; atomic write; corrupt or missing → defaults (OFF) |
| `telegram-status.json` | Node `run --managed` | see below; atomic write every 2 s and on change; deleted at clean exit |
| `telegram-launch.json` | installer | `{ "main": "<abs path to dist\\telegram\\main.js>" }` (§4.6) |
| `telegram.lock`, `telegram-state.json`, `telegram-ai-usage.json` | Node | unchanged |

`telegram-status.json` (**no token, no chat/user IDs, no message text, no account names**; a shared fixture pins it):

```json
{ "protocol": 1, "pid": 4242, "startedAt": "2026-10-19T12:00:00.000Z", "updatedAt": "2026-10-19T12:05:02.000Z",
  "phase": "running",                       // starting | running | degraded | stopping
  "bridge": "connected",                    // connected | unreachable | agent-off | restarted
  "delivery": "ok",                         // ok | retrying | disabled
  "disabledReason": null,                   // TOKEN_REJECTED | DESTINATION_UNAVAILABLE | CHAT_MIGRATED
  "mode": "private",                        // private | group | topic
  "botUsername": "example_bot",
  "queue": { "text": 0, "pictures": 0 },
  "lastSendOkAt": "2026-10-19T12:04:50.000Z",
  "commandsEnabled": true,
  "ai": { "enabled": false, "dailyTokens": 0, "dailyCap": 10000, "monthlyUsd": 0, "monthlyCap": 5 } }
```

The window treats `updatedAt` older than 15 s as **Not responding**.

### 4.3 Machine protocol (new; Node side, W0)

`node main.js machine <command>`: reads **one JSON line** from stdin, writes **JSON lines** to stdout (the last has `"final": true`),
diagnostics only to stderr (redacted). stdout carries nothing else. Every message has `"protocol": 1`. Unknown request fields are
rejected. The process exits 0 even for protocol-level failures (they are `{"final":true,"ok":false,"error":"CODE"}`); a non-zero exit
means a crash. Reading EOF before the request, or a later line `cancel`, aborts.

| Command | Request | Events / result |
|---|---|---|
| `probe-token` | `{token}` | `{ok, botUsername}`; wrong token → `TOKEN_REJECTED` |
| `capture` | `{token, mode}` | first `{event:"code", code, instruction}` (text for the window to show), then `{final, ok, chatType, mode, threadId?, userId, chatId}`; 180 s limit; takes the lock (`LOCK_HELD` if a notifier runs); uses `enrollmentMessage` (F9); removes the webhook as setup does |
| `save` | `{token, mode, destination, allowedUserIds, options…}` | validates with `parseConfig`, **sends the test message first, then writes atomically** (F9 order); merges previous values like setup; forces `ai.enabled=false`; stores `botToken`; `{final, ok, testMessageSent}`; takes the lock |
| `config-get` | `{}` | the config **without the token** plus `{hasToken, dataDirLooksSynced}` and the **effective** values: `phoneOverrides: { fills: null\|"plan"\|"all"\|"off", muteUntil: null\|iso }` read from `telegram-state.json` (the phone's `/fills` and `/mute` win over the config, `setup.ts:122-135`), and `ai.enabled` as currently persisted. Read-only, no lock (writes are atomic) |
| `config-set` | `{patch}` | whitelist only: `notify.*`, `audience.*`, `screenshot.onFill/inGroup`, `heartbeatHours`, `commands.enabled`, `allowedUserIds` (never empty), `ai.enabled` (`true` only with `"acknowledged": true`), `clearPhoneFillsOverride: true`; anything else → `UNKNOWN_FIELD`; atomic write; **takes the lock** (`LOCK_HELD` if a notifier runs: the running process also writes `ai.enabled` and the state file, so the window always stops it first) |
| `doctor` | `{}` | the existing checks as JSON (`PASS/FAIL/INCONCLUSIVE`); `INCONCLUSIVE` is never a pass |

`--version --json` prints `{ "protocol": 1, "bridgeVersion": "…", "telegram": true }` and exits 0 (the handshake, F19).
`setup.ts` is refactored so the terminal wizard and `save` share one `buildConfig(...)`; terminal `setup|doctor|run` behave
exactly as today and every existing test stays green.

### 4.4 Managed mode and exit codes (new; Node side, W0)

`run --managed` = `run` plus: stdin watcher (`stop` line or EOF → abort, normal drain, lock released, status file removed); status file
writer; and permanent-error exits. `stop quiet` additionally suppresses the "notifier stopping" phone notice (§12 Q3 default: send it).

| Exit | Meaning | Supervisor |
|---|---|---|
| 0 | clean stop | Off |
| 10 | config missing or invalid | Needs setup, no restart |
| 11 | token rejected (HTTP 401) — from `sender.ts:127` path, via a new `disabledReason` | Needs attention, no restart |
| 12 | destination unavailable / chat migrated (400/403/404/migrate) | Needs attention, no restart |
| 13 | lock held by another instance | retry ×10, then Busy |
| other | crash | backoff policy |

In managed mode the sender's `disabled` state (F11) writes the status reason and then exits with 11/12. Non-managed `run` keeps today's behavior.

### 4.5 Locating Node and the notifier (core, pure; W1)

Order, first existing wins, each result shown in the tab with its source:
1. `telegram-window.json` `notifierPath` / `nodePath` (set by **Browse…**, which validates by running `--version --json` / `--version`).
2. `<data>\telegram-launch.json` → `main`.
3. `<data>\app\mcp-server\dist\telegram\main.js` (release install). **Reject a copy whose handshake says it has no Telegram** (F19).
4. Node: search the process `PATH`, then `%ProgramFiles%\nodejs\node.exe`, then `%LOCALAPPDATA%\Programs\nodejs\node.exe`; require **Node ≥ 20**.
Handshake mismatch (`protocol` differs) → "Update needed", never launch.

### 4.6 Installer changes (W2/W4)

- `install-addon.ps1` writes `telegram-launch.json` **only when run from a git checkout** (`<repo>\.git` exists) **and**
  `<repo>\mcp-server\dist\telegram\main.js` exists; otherwise it prints "build the notifier: `cd mcp-server; npm ci; npm run build`".
  In a release package the same script runs from the extracted folder; it must **not** point the launch file at that temporary folder.
- `install.ps1` (release) records `<data>\app\mcp-server\dist\telegram\main.js` instead.
- `test-installer.ps1` gains checks for both cases against its fake NinjaTrader folder. `package-release.sh` also ships `docs/TELEGRAM.md`.
- Both installers still touch only our own files; nothing under NinjaTrader's csproj/Config/UI/workspaces (RULE 4).

### 4.7 The tab (sketch; W2 basic, W3 complete)

```
Telegram
 [●]  Telegram                                             [ ON ]
      Running · @example_bot · private chat · up 2 h 14 m
      Agent on · bridge connected · queue 0 · last message sent 12:41

 Connection                                  [ Set up / change… ] [ Send test ] [ Run check ]
   Bot @example_bot · destination private chat · allowed users 1 (IDs hidden by the eye)

 What it sends                                                       
   Fills  (•) plan only  ( ) all  ( ) off      [x] alerts  [x] connection  [x] Agent on/off
   Plan states: triggered ▪ filled ▪ held ▪ cancelled ▪ expired ▪ disarmed ▪ failed ▪ completed ☐
   [ ] show account names in text   chart pictures [x]   heartbeat [ off ]        [ Apply (restarts Telegram) ]

   Phone override active: fills = all (set with /fills on the phone)              [ Clear override ]   (shown only when one exists)
 Phone commands   [x] enabled   (/disarm, /disarmall, /pause always ask for your confirm button)
 Claude chat      OFF   [ Turn on… ]   today 0 / 10000 tokens · month $0.00 / $5.00

 Program          Node ✓ (source) · Notifier ✓ (source, version matches) · [ Browse… ] [ Open data folder ]
```

- Setup wizard (W3), inside the tab, no terminal: **1** paste the bot token in a `PasswordBox` (BotFather step explained in one
  sentence) → `probe-token`; **2** choose private / group / topic (group and topic show the audience warning and member count);
  **3** the window shows the code and the exact text to send, waits (Cancel available) → `capture`; **4** shows the captured destination
  and user ID and asks Luis to confirm; **5** choices (allowed extra numeric IDs, fills, alerts, account names, pictures); **6** `save`
  (test message first). If Telegram is ON the window turns it OFF first (the lock is exclusive, F8) and restores the previous state after.
- The eye (`ScreenPrivacy`, `BridgeWindow.cs:75-107`) also masks chat and user IDs in this tab.
- Window width stays 780 (`BridgeWindow.cs:176`); the pane scrolls like Settings (`TradeSettingsPane.cs:132`).
- The existing tabs, tiles, switches and Settings pane do not change. `TabNames` becomes
  `Controls, Settings, Plans, Alerts, Telegram, Activity, Settings queue, Connection` and `panes.Add` follows that order (F3).

## 5. Safety model (non-negotiable; each rule has a test or a diff guard)

1. **No order path.** `OrderGateway.cs`, `TradeHandler.cs`, `DirectTrade.cs`, `ManageRunner.cs`, `PlansHandler.cs`, `PlanEngine.cs`,
   `ControlHandler.cs`, `Routes`/`Router`, the MCP tools and profiles are **not edited**. `git diff --stat main...HEAD` on those paths prints nothing.
2. **No new bridge route and no new MCP tool.** The 14-route pin (F13) stays; the independent literal is not edited.
3. **Window only.** Neither a route nor an MCP tool can turn Telegram on, off or reconfigure it (the same rule as Ultra and the ceiling,
   `TradeSettingsPane.cs:11-17`). The agent cannot reach `telegram-window.json`, `telegram.json` or the machine commands.
4. **Phone commands unchanged** (D-072): only `/disarm`, `/disarmall`, `/pause`, each behind a confirm button; no arm, no enter, no cancel.
5. **Token hygiene.** A fake token built at runtime must appear in none of: any stdout/stderr captured by the AddOn, `telegram-status.json`,
   `BridgeLog`, `ActivityLog`, process arguments, the child's environment, exception text. Tests assert each.
6. **AI starts OFF** and setup/`save` force it OFF. The window's AI switch needs an explicit confirmation text (what goes to Anthropic).
7. **The notifier cannot disable NinjaTrader's own alerts**, and a dead or stuck notifier cannot block NinjaTrader's thread (§4.1).
8. **Failure of anything Telegram never fails the bridge.** Every `TelegramHost`/pane call is wrapped; an exception is logged
   (type name only) and the tab shows the error. The host, window and routes keep working. (Pattern: `BridgeHost.Unavailable`, `BridgeHost.cs:290-294`.)
9. **No execution of repo or downloaded code from the window.** The window only runs the Node and `main.js` the locator resolved (§4.5),
   with fixed arguments; arguments are never built from chat or phone content.

## 6. Files: what may be touched (Luis names these paths by handing this plan over)

**New:**
- `mcp-server/src/telegram/{status,managed,machine,build-config}.ts`; `mcp-server/test/unit/telegram-{managed,machine,status}.test.ts`;
  `mcp-server/test/helpers/**` (additive)
- `core/src/Telegram/*.cs` (namespace `AgentBridge.Core.Telegram`); `core/tests/Telegram/*.cs`
- `shared/fixtures/telegram/*.json`
- `addon/AddOns/AgentBridge/{TelegramHost,TelegramPane,JobObject}.cs`
- `design/TELEGRAM-IN-WINDOW.md` (this file)

**Existing files, narrow edits only:**
- `mcp-server/src/telegram/{main,setup,sender,notifier,config,lock}.ts`: only what §4.3/§4.4 need; terminal behavior byte-identical; existing tests untouched
- `addon/AddOns/AgentBridge/AgentBridgeAddOn.cs`: two small calls in `StartHost`/`StopHost` (≈6 lines)
- `addon/AddOns/AgentBridge/BridgeWindow.cs`: `TabNames`, one `panes.Add`, the `SelectTab` refresh hook (≈6 lines)
- `scripts/install-addon.ps1` (§4.6), `scripts/install.ps1`, `scripts/test-installer.ps1`, `scripts/package-release.sh` (ship `docs/TELEGRAM.md` and `scripts/lib-telegram-launch.ps1`)
- **New:** `scripts/lib-telegram-launch.ps1`, `scripts/test-telegram-launch.ps1`
- `.github/workflows/ci.yml`: **one additive step** running `scripts/test-telegram-launch.ps1` (W2); nothing else in `.github/`
- `docs/TELEGRAM.md`, `docs/INSTALL.md`, `docs/PRIVACY.md`, `design/PENDING-TESTS.md`, `design/SESSIONS.md`, `design/DECISIONS.md`
  (record decisions only), `CHANGELOG.md` (`[Unreleased]` only); generated context pack via `python scripts/build_context_pack.py`

**Must not touch (stop and ask Luis):** every file listed in §5.1; `core/src/Http/**` (the bridge's request path; see the W6 contingency in §4.1); `.github/` except the one additive step above; `CLAUDE.md`; `AGENTS.md`; `VERSION`;
`mcp-server/package.json` and `package-lock.json` (no new dependency); `tsconfig.json`; `mcp-server/src/{index,server,redact}.ts`;
`mcp-server/src/tools/**`, `bridge/**`, `schemas/**`; `addon/Indicators/**`; `shared/vectors/**`; **NinjaTrader's own files**
(`NinjaTrader.Custom.csproj`, `Config.xml`, `UI.xml`, workspaces). The AddOn may use **only** the assemblies in F17.

## 7. Working rules, git workflow and checks

Rules: CLAUDE.md RULE 0–5 and AGENTS.md bind you. RULE 1: no real token, chat ID, user ID, account number, price or screenshot in the repo;
tests build fake values at runtime (e.g. `["123456789", "TEST", "not-a-real-token"].join(":")`). RULE 2: say **type-checked, not run** for
anything not observed in NinjaTrader or against real Telegram; separate verified from inferred. Never install into NinjaTrader, never
start the bridge, never call an `nt8` tool, never flip a switch, never run the notifier against the real bridge or Telegram: Luis does (§10).

Git: one phase = one branch = one PR from a fresh `main` (`codex/tgw-0` … `codex/tgw-4`); commit after every numbered step and push; open a
**draft** PR after the first push; never force-push, never push to `main`, **never merge unless Luis says "merge it" in that session**;
paste the check output in the PR; a failing check you cannot fix: stop, push, write it under "Plan issues". Start phase N+1 when Luis says
N is merged — except W2 and W3, which are developed as stacked drafts and **installed together** (§8).

Checks (all must pass before a PR is ready):

```
cd mcp-server
npm ci && npm run typecheck && npm test && npm run build
# PowerShell: $env:CONTRACT_USE_FAKE='1'; $env:CONTRACT_ALLOW_WRITES='1'; npm run test:contract   (BOTH, same process; never without them)
CONTRACT_USE_FAKE=1 CONTRACT_ALLOW_WRITES=1 npm run test:contract
cd ..
dotnet build core/AgentBridge.Core.csproj -c Release        # both targets, warnings are errors
dotnet test core/tests
powershell -ExecutionPolicy Bypass -File scripts/typecheck-addon.ps1     # MANDATORY from W2 (AddOn C#)
# installer: test-installer.ps1 needs an EXTRACTED release folder, exactly as CI passes it (F23):
bash scripts/package-release.sh      # Git Bash or Linux; builds dist-release/nt8-agent-bridge-<ver>.zip (needs node, npm; zip or PowerShell)
#   extract the zip into an empty temp folder, then:
powershell -ExecutionPolicy Bypass -File scripts/test-installer.ps1 -Package <extracted folder>   # from W2/W4 (installer edits); if you cannot build the zip, say 'runs in CI only'
powershell -ExecutionPolicy Bypass -File scripts/test-telegram-launch.ps1                       # from W2
python scripts/build_context_pack.py --check ; node scripts/version.mjs check
git diff --stat main...HEAD                       # only the paths of §6
git diff --stat main...HEAD -- core/src/Http addon/AddOns/AgentBridge/OrderGateway.cs addon/AddOns/AgentBridge/TradeHandler.cs addon/AddOns/AgentBridge/DirectTrade.cs addon/AddOns/AgentBridge/ManageRunner.cs addon/AddOns/AgentBridge/PlansHandler.cs addon/AddOns/AgentBridge/PlanEngine.cs addon/AddOns/AgentBridge/ControlHandler.cs mcp-server/src/tools mcp-server/src/bridge mcp-server/package.json mcp-server/package-lock.json .github CLAUDE.md VERSION   # must print nothing
```

Never run `npm run test:contract` without `CONTRACT_USE_FAKE=1` (`test/contract/helpers.ts` would read the real `session.json`). New tests create
their own temporary `NT8BRIDGE_DIR`, their own fake bridge and fake Bot API on `127.0.0.1`, and **refuse to run** against anything else.
Child-process tests spawn the real built `dist/telegram/main.js` with those fakes, never the developer's data folder.

## 8. Phases

Dependencies: W0 → W1 → W2 → W3 → W4; **W5 is Luis's**. C# recompiles exactly once, at the install after W3.

### W0 — Node: managed mode, machine protocol, status file (no C#; branch `codex/tgw-0`)

Fully testable here. Nothing about NinjaTrader changes.
- **TGW-0.1** `main.ts`: accept `--version --json`, `run --managed`, `machine <command>`; the existing `setup|doctor|run` paths unchanged.
- **TGW-0.2** `status.ts`: atomic status writer (§4.2), 2 s tick, removed at clean exit; `shared/fixtures/telegram/status-*.json` (running, degraded,
  disabled-token, disabled-destination, stale). Test: a fake token appears nowhere in the file; no ID, no message text.
- **TGW-0.3** `managed.ts`: stdin `stop` / `stop quiet` / EOF → abort, lock released. Test with a **real child process**: send `stop`; close stdin;
  kill the writer; assert lock gone, status file gone, exit 0, bounded time.
- **TGW-0.4** sender `disabledReason` + managed exit codes 10-13 (§4.4). Test each code against the fake Bot API (401, 403, migrate) and a held lock.
- **TGW-0.5** `machine.ts` skeleton + `probe-token`; protocol rules (one request line, final line, unknown field rejected, stdout JSON only).
- **TGW-0.6** `capture` (code event, then captured/timeout/cancel; `LOCK_HELD`); reuse `enrollmentMessage`.
- **TGW-0.7** extract `build-config.ts` from `setup.ts`; `save` (test message **then** write; refused if the test message fails; AI forced off;
  merge with previous). Terminal setup tests stay green unchanged.
- **TGW-0.8** `config-get` (no token; `dataDirLooksSynced` = path contains `OneDrive`), `config-set` (whitelist, atomic), `doctor` as JSON.
- **TGW-0.9** docs (`docs/TELEGRAM.md` "managed mode"), `PENDING-TESTS.md` section, source-parity test: the machine/managed layer adds **no** bridge route
  (route pin unchanged), a test of `privateDirectory()` in a temp **release layout** (`<tmp>/data/app/mcp-server/dist/telegram`; data folder allowed, a folder inside `app\` refused),
  SESSIONS block, context pack.
- **Acceptance:** all checks of §7 green; `git diff` of the existing 47 emitted JS files for the normal MCP server byte-identical to `main` (the
  overnight baseline method in SESSIONS 2026-10-19); no new dependency.

### W1 — core C#: pure logic and shared fixtures (branch `codex/tgw-1`, after W0)

Files: `core/src/Telegram/{TelegramStatus,MachineLine,NotifierLocator,SupervisorPolicy,WindowSettings}.cs`, tests, `shared/fixtures/telegram/**`.
- **TGW-1.1** `TelegramStatus.Parse` + staleness (15 s) + unknown/extra fields tolerated, missing required fields → `Invalid`. Reads W0's fixtures.
- **TGW-1.2** `MachineLine` request/event encode and parse (uses the existing core JSON, `AgentBridge.Core.Json`); the same fixtures as TS.
- **TGW-1.3** `NotifierLocator` with an injected file/PATH probe (§4.5), including "stale release copy without Telegram" and "Node < 20".
- **TGW-1.4** `SupervisorPolicy`: states `Off, Starting, Running, Degraded, Backoff, NeedsSetup, NeedsAttention, Busy, Failed, NotInstalled`; table-driven
  tests for every transition, the backoff schedule, the 5-in-10-minutes cap, permanent codes, lock-held retries, "stop during backoff".
- **TGW-1.5** `WindowSettings`: atomic write, corrupt file → OFF defaults, unknown fields ignored, never stores a token.
- **Acceptance:** `dotnet build -c Release` (net48 and net8.0, warnings are errors) and `dotnet test core/tests` green; "the core never references
  NinjaTrader" CI step still passes; **C# 7.3-compatible syntax only** (F16).

### W2 — AddOn runtime: process, status, basic tab (branch `codex/tgw-2`, after W1; installed together with W3)

Files: `TelegramHost.cs`, `JobObject.cs`, `TelegramPane.cs` (basic), the two small hooks (§6), `install-addon.ps1`, `install.ps1`, `test-installer.ps1`.
- **TGW-2.1** `JobObject.cs` (P/Invoke, optional by design).
- **TGW-2.2** `TelegramHost`: locate → handshake → start child (§4.1) → async read of both pipes (redacted ring) → `Snapshot` (policy state + status file) →
  `Stop` (signal, bounded wait, kill) → backoff timer on the thread pool. All calls wrapped (§5.8). Never touches the UI thread.
- **TGW-2.3** hooks in `AgentBridgeAddOn.StartHost/StopHost`; `TabNames`/`panes.Add`/`SelectTab` for the "Telegram" tab.
- **TGW-2.4** basic pane: ON/OFF switch (the pane builds its **own** row from `PillToggle` and `BridgeWindowStyle`, as `TradeSettingsPane.cs:33-46` does: `SwitchRow` is private to `BridgeWindow`, F24, and copying it into the window would break the ≈6-line limit; D-043: no greyed-out controls), status
  lines, Program section with **Browse…**, **Open data folder**; "Not set up yet" until W3. Refresh with a `DispatcherTimer` (2 s) only while the tab is visible.
- **TGW-2.5** installer launch file (§4.6): the logic is one function `Write-TelegramLaunchFile` in a new dot-sourced `scripts/lib-telegram-launch.ps1` (used by `install-addon.ps1`, shipped by `package-release.sh`), tested by a new `scripts/test-telegram-launch.ps1` on temp folders (git checkout with a built notifier → file written; checkout without a build → not written and a hint printed; extracted package without `.git` → not written). One additive CI step runs it (F23). `test-installer.ps1` keeps testing `install.ps1`; add its case for the release path (`<data>\app\mcp-server\dist\telegram\main.js`).
- **Acceptance:** `typecheck-addon.ps1` 0 errors/0 warnings; no assembly outside F17 referenced; the §7 diff guards print nothing; **type-checked, not run**.

### W3 — Setup wizard, settings, doctor, AI switch (branch `codex/tgw-3`, stacked on W2)

Files: `TelegramPane.cs` (complete), `TelegramHost.cs` (`RunMachine`: spawn one machine command, write one line, read event lines asynchronously, timeout, cancel).
- **TGW-3.1** wizard steps 1-6 (§4.7) with Cancel at every wait; the PasswordBox is cleared after use; the token is never shown, logged or echoed.
- **TGW-3.2** sequencing: if ON → stop → machine command → restart to the previous state; if the machine command fails, restore the previous state and say why.
- **TGW-3.3** settings controls bound to `config-get`/`config-set`; **Apply** = stop → set → start (the config loads once, and `config-set` takes the lock). The tab shows the **effective** values: when `phoneOverrides.fills` is set it says so and offers **Clear override** (`clearPhoneFillsOverride`), and a mute from the phone is shown with its end time. Validation messages from Node, not C#.
- **TGW-3.4** Run check (`doctor`), Send test, AI switch with its confirmation, read-only usage lines from the status file, eye masking of IDs, OneDrive-synced data-folder warning.
- **TGW-3.5** foreign-instance message (lock held by a pid that is not our child): "running outside NinjaTrader (PID n); close its window or remove its task; the window never stops it".
- **Acceptance:** typecheck clean; the C# change list (`git diff --stat` for `addon/`) is only the files of §6; **type-checked, not run**. W2+W3 are merged together before Luis installs.

### W4 — Packaging and docs (branch `codex/tgw-4`; no C#)

- `package-release.sh` ships `docs/TELEGRAM.md`; `test-installer.ps1` covers it; `docs/INSTALL.md` explains the two layouts (source / release) and the **single-install
  migration** (§9); `docs/TELEGRAM.md` rewritten window-first (terminal route kept as "advanced / fallback"); `docs/PRIVACY.md`; CHANGELOG; context pack.
- **Acceptance:** CI green including release package and both installer jobs.

### W5 — Luis installs and probes (§10). The executor does not take part.

## 9. Install, migration and rollback (owner only)

- **When:** only in an idle window. `bridge_status` shows no plan armed or held, nothing triggered. The recompile restarts the bridge and **disarms plans**.
  Use `install-addon.ps1 -Live -Wait` (exit 0 ok; 1 bridge did not start; 2 compile error; 3 refused: triggered plan). **Never `-Force`.**
- **Before installing:** tag the current `main` (`git tag pre-tg-window`) and note the newest folder in `<data>\backups\install-*`. That tag is the rollback.
- **Rollback:** check out the tag in the repo, run `install-addon.ps1 -Live -Wait` again (or with NinjaTrader closed, without `-Live`). A compile error in any AddOn file
  stops the whole bridge from loading, so a failed install is rolled back, not patched under pressure.
- **Source install (today, keep):** `cd mcp-server; npm ci; npm run build`, then `install-addon.ps1 -Live -Wait`. The MCP client config is **not** touched.
- **One-install migration (optional, later, Luis's call):** a release zip's `install.ps1` copies the MCP server to `<data>\app\mcp-server` (stable path) and records the notifier there;
  Luis would then repoint ChatGPT/Claude from the repo's `dist` to that path. Not required for Telegram to work and not part of any phase.

## 10. Owner probes (written into `PENDING-TESTS.md` by W4; pass/fail and timing only, no IDs or screenshots in the repo)

Everything from `PENDING-TESTS.md` (P-TG0a, P-TG1…P-TG6) stays pending. New:
- **P-TW1 install:** `-Live -Wait` exit 0, bridge back, the Telegram tab exists, Telegram is OFF, every other tab and switch unchanged; ChatGPT/Claude still answer through MCP.
- **P-TW2 locator:** the tab finds Node and the notifier from NinjaTrader's own PATH and shows a matching version; if not, Browse… works.
- **P-TW3 setup in the window:** token → code → phone → confirm → test message arrives; no terminal; the token is never displayed.
- **P-TW4 on/off:** ON → Running within ~10 s, `/status` from the phone works; OFF → stops; no `node.exe` left (Task Manager), lock file gone.
- **P-TW5 NinjaTrader exit:** close NinjaTrader → no `node.exe` (and no `claude`/MCP child) remains within ~10 s; reopen → starts again when ON.
- **P-TW6 recompile (idle), the MCP-safety probe:** with Telegram ON press F5. Pass: exactly one notifier afterwards, no duplicate; the bridge log line `listening on 127.0.0.1:<port> (attempt N)` shows **N = 1 or 2**
  and an MCP call (`bridge_status`) answers immediately. **Fail = attempt ≥ 6 or no bind**: switch Telegram OFF, keep it OFF, report it (W6 contingency, §4.1). Repeat once with Telegram OFF to compare.
- **P-TW7 crash:** end `node.exe` in Task Manager → window shows backoff and recovers; five kills in 10 minutes → Stopped with a message.
- **P-TW8 revoked token:** BotFather `/revoke` → the tab says **Token rejected**, no restart loop.
- **P-TW9 foreign instance:** run the old terminal notifier → the tab says it runs outside; stop it → the tab can start.
- **P-TW10 settings:** change Fills to `all`, Apply → restarts; behavior follows (manual Sim fill notifies). Eye on → IDs masked.
- **P-TW11 AI switch (optional):** confirmation appears; usage lines update; `/ai off` on the phone is reflected.
- **P-TW12 pipes and consoles:** leave it running through a busy period; the notifier never stalls (no pipe back-pressure), NinjaTrader stays responsive, and **no console window flashes** on screen when a picture is sent or AI chat answers (F25).

## 11. Lessons from `TELEGRAM-PLAN-REVIEW.md` applied, plus what could still go wrong

| Review finding | Applied here |
|---|---|
| R1 contract command can hit the real bridge | §7 sets both variables in the same process; new tests refuse non-fake targets |
| R2/R3 fake accepted what the real AddOn rejects or labels differently | shared JSON fixtures read by TS and C#; machine/status tests spawn the **real built** `main.js`; C# logic is in `core/` and CI-tested; AddOn-only code is labelled type-checked, not run |
| R4 route pin | unchanged 14-route literal; §5.2 diff guard; no route added |
| R5 restart recovery | stays in the notifier (F12); the supervisor restarts the **process**, never replays an action |
| R6 pacing, R8 AI limits | untouched; AI switch only exposes what exists, off by default, confirmation required |
| R7 one owner per bot/config, atomic state, lock | one owner (`TelegramHost`); lock-held handling and exit 13; window sequencing off → setup → restore (§4.1, W3) |
| Gap: token, config fields, distribution | token path §3.6/§5.5; `config-set` whitelist; §4.6 installer cases |

New traps this plan closes (each has a test or an owner probe): the child inheriting the bridge's listening socket (→ short grace + kill, order, P-TW6 evidence; contingency W6; not testable in CI, F22); no graceful stop for a child on Windows (→ stdin protocol); orphaned grandchildren after a force kill
(→ Job Object, inferred); `StopHost` blocking NinjaTrader (→ signal and return); F5 lock race (→ retry, exit 13); full stdout pipe deadlock (→ async reads);
the installed `app\` copy without Telegram and a version number that can't tell it apart (→ handshake, F19); an installer writing a launch file that points at a temporary extraction
folder (→ git-checkout test); a new AddOn reference breaking compilation (→ F17, no new assembly, typecheck); sync of the data folder to a cloud drive (→ warning);
permanent Telegram errors that never exit (F11 → managed exit codes).

**Biggest remaining risk:** the AddOn is one compilation unit. A compile error in any new `.cs` file stops the whole bridge from loading after the recompile (and ChatGPT/Claude lose MCP).
Mitigations: C# 7.3 only, only F17's assemblies, `typecheck-addon.ps1` mandatory, all logic in `core/` with `dotnet test`, ≤ 12 changed lines in existing AddOn files, install
only in an idle window with the tag-based rollback of §9. None of this proves NinjaTrader accepts it; P-TW1 does.

**Rough size (estimate, not measured):** W0 ≈ 700-1,000 lines TS + tests; W1 ≈ 500 lines C# + tests; W2 ≈ 600 lines C#; W3 ≈ 900 lines C# UI; existing C# files change by ≈ 12 lines.

## 12. Owner questions — each has a stated default; answer only to change it

| # | Question | Default used if you don't answer |
|---|---|---|
| Q1 | Should the notifier keep running after NinjaTrader closes? | **No.** It stops with NinjaTrader (a final "stopping" message is sent) |
| Q2 | Start automatically with NinjaTrader when it is ON? | **Yes.** After install it is OFF until you click |
| Q3 | Phone notice "Telegram stopping/started" on every recompile or restart? | **Send them** (they tell you the bridge restarted and plans disarmed) |
| Q4 | Bot token storage | **Private file in the data folder, written by Node** (the guide's documented option; the data folder is `%LOCALAPPDATA%`, not synced). Encryption (DPAPI via P/Invoke) only later if you ask |
| Q5 | Add extra allowed users by "forward a message" in the window? | **Numeric IDs only** in the window (forwarding stays in the terminal wizard) |
| Q6 | Claude chat switch in the window? | **Yes**, with a confirmation text; off by default |
| Q7 | Window stops a Telegram notifier started outside NinjaTrader? | **Never kills foreign processes**; shows how to stop it |
| Q8 | A Telegram tile in the header next to Agent / Charts / Plans? | **No** (tab only) |
| Q9 | Move to the release install now (`install.ps1`, MCP at `<data>\app`)? | **No.** Keep the source install; MCP clients untouched |

## 13. Prompt to paste into ChatGPT / Codex

> You are working in the repo `iluisgm/nt8-agent-bridge` (clone it, start from a fresh `main`). Until Luis merges the plan, `design/TELEGRAM-IN-WINDOW.md` exists only on branch
> `claude/telegram-in-window`: read it from there (`git fetch origin claude/telegram-in-window`, `git show origin/claude/telegram-in-window:design/TELEGRAM-IN-WINDOW.md`), but build on a fresh branch cut from `main`.
> Read `AGENTS.md`, then `CONTEXT-PACK.short.md`, then `design/TELEGRAM-PLAN.md`, `design/TELEGRAM-PLAN-REVIEW.md` and `design/TELEGRAM-IN-WINDOW.md` completely before doing anything. Luis names the paths listed in §6 of `TELEGRAM-IN-WINDOW.md` as editable for
> this work (owner-directed coding session) and the "must not touch" list stays untouched. Do **W0 only** now (§8), on branch `codex/tgw-0`, one numbered step at a time: commit and push after
> every step, open a draft PR after the first push, run the checks of §7 (the contract suite only with `CONTRACT_USE_FAKE=1` and `CONTRACT_ALLOW_WRITES=1`) and paste the results in the PR.
> Never install into NinjaTrader, never start the bridge, never call an `nt8` tool, never run anything against the real bridge or real Telegram, never create or edit a NinjaTrader file,
> never push to `main`, never merge unless Luis says "merge it" in this session. Every claim about existing code needs a `file:line`; say "type-checked, not run" wherever it applies.
> If the plan contradicts the code, the code wins: stop and write it under "Plan issues" in the PR instead of guessing. When W0 is done and its PR is green, stop and tell Luis.
> W1 starts only after Luis says W0 is merged; W2 and W3 are installed together, once, by Luis, in an idle window.
