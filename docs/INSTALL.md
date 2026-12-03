# Install — NT8 Agent Bridge (Windows PC with NinjaTrader 8)

> **Status:** reading and drawing work in NinjaTrader; the rest is built task by task (`design/BUILD-PLAN.md`).
> Use a **Sim** account for everything while building.

## Prerequisites

- Windows with NinjaTrader 8 (tested versions are recorded in `design/PROBES.md`).
- Node.js ≥ 20 (for the MCP server).
- PowerShell: the built-in Windows PowerShell 5.1 is enough.
- From source only: git and a clone of this repository (below: `<repo>`).

## Install a release (recommended)

A release is one zip, `nt8-agent-bridge-<version>.zip`, with an installer. You can get it from the repository's
**Releases** page, or from the **Artifacts** of any green CI run (untagged builds).

1. **Check the download** (optional): `Get-FileHash .\nt8-agent-bridge-<version>.zip` must show the hash in the
   `.sha256` file next to it. Then extract the zip to an empty folder.
2. **Close NinjaTrader.** In the extracted folder, first see what would happen, then install:

   ```powershell
   powershell -ExecutionPolicy Bypass -File .\install.ps1 -WhatIf
   powershell -ExecutionPolicy Bypass -File .\install.ps1 -RegisterClaudeCode
   ```

   The installer does these steps in order:
   - It checks every file against `MANIFEST.sha256`. A damaged download changes nothing.
   - It installs the NinjaTrader files with the same rules and backups as step 1 below.
   - It copies the MCP server to `%LOCALAPPDATA%\NT8AgentBridge\app\mcp-server`.
   - With `-RegisterClaudeCode`, it registers the server in Claude Code.
   - It prints the lines to add for Claude Desktop. It never edits Claude Desktop's config itself.
3. **Start NinjaTrader** and compile once: **New > NinjaScript Editor**, then **F5**. Instead of F5 you can run
   `powershell -ExecutionPolicy Bypass -File .\scripts\install-addon.ps1 -Live -Touch` from the same folder.
   Then follow step 2 below from point 3 (open the window, add the helper to your charts).

**Upgrade:** download the new zip and run its `install.ps1` the same way. It shows `Upgrading 0.2.0 -> 0.3.0`. It backs
up the NinjaTrader files and the previous MCP server first, keeping the 3 newest server backups. The server's path
does not change, so your MCP client needs no new setup: just restart it.

The installer refuses to install an older version over a newer one unless you add `-AllowDowngrade`.

**Uninstall:** `powershell -ExecutionPolicy Bypass -File .\install.ps1 -Uninstall -RegisterClaudeCode`. This removes
our NinjaTrader files and the installed MCP server, then removes the `nt8` entry from Claude Code. Your data stays (see
"Where things live").

The installed version is recorded in `%LOCALAPPDATA%\NT8AgentBridge\installed.json`; the bridge window's title shows
it too.

## From source (developers)

### 1. Install the AddOn files (NinjaTrader closed)

```powershell
cd <repo>
powershell -ExecutionPolicy Bypass -File scripts\install-addon.ps1 -WhatIf   # shows what it would do
powershell -ExecutionPolicy Bypass -File scripts\install-addon.ps1
```

The script refuses to run while NinjaTrader is open. It copies **only** our files:

| From | To (`Documents\NinjaTrader 8\bin\Custom\…`) |
|---|---|
| `core\src\**\*.cs` | `AddOns\AgentBridge\Core\` |
| `addon\AddOns\AgentBridge\*.cs` | `AddOns\AgentBridge\` |
| `addon\Indicators\AgentBridgeHelper.cs` | `Indicators\AgentBridgeHelper.cs` |

Before changing anything it backs up the previously installed copies to
`%LOCALAPPDATA%\NT8AgentBridge\backups\install-<timestamp>\`. It never touches NinjaTrader's project file,
`Config.xml`, `UI.xml`, workspaces or templates. Keep your own adapters in their **own** folder
(`AddOns\<YourName>\`): the install replaces the whole `AddOns\AgentBridge\` folder.

### 2. Compile and open

1. Start NinjaTrader.
2. **New > NinjaScript Editor**, then compile (**F5**). There must be no errors.
3. **Control Center > New > Agent Bridge** opens the bridge window.
4. On every chart the agent should work with: **Indicators…** → add **Agent Bridge Helper**. Add it **last** (after your other
   indicators): at a bar close the bridge then reads their values for the closed bar (checked 2026-09-29; an
   indicator added after the helper may not have computed that bar yet).
5. **After any later compile** (F5 in the NinjaScript Editor, or `-Live` below), the bridge reloads the helper charts
   itself within about 20 s (D-032). A chart in a tab that is not selected reconnects when you open that tab. A chart
   that runs a **strategy** is never reloaded automatically (a reload restarts the strategy): press **F5** on it
   yourself; the window's Activity tab names it. A normal NinjaTrader start needs none of this.

### Updating while NinjaTrader runs (`-Live`, D-031)

```powershell
powershell -ExecutionPolicy Bypass -File scripts\install-addon.ps1 -Live
```

**With `-Wait` (recommended):** `install-addon.ps1 -Live -Wait` copies, then waits up to 45 s for NinjaTrader to
recompile and restart the bridge, and says how it went, so you do not press F5 in the NinjaScript Editor:

| Exit | Message | What to do |
|---|---|---|
| 0 | `Recompiled: bridge <version> is running` | nothing (or F5 on a chart that runs a strategy, step 5) |
| 1 | `The bridge FAILED to start …` + the log line | read the line; the bridge stays stopped until fixed (safe) |
| 2 | `NinjaTrader did not recompile (a compile error?)` | look at the NinjaScript Editor's errors (a screenshot), fix, run again |

It warns first when a plan is armed or held: the recompile disarms it (`BRIDGE_RESTARTED`). It is a local script, not
an MCP tool.

After an install with NinjaTrader **closed**, NinjaTrader does not compile by itself at start. Start it, then run
`install-addon.ps1 -Live -Touch`: it recompiles everything within ~10 s (no F5 in the NinjaScript Editor needed).

Overwrites only the AddOn files that changed (after the same backup). NinjaTrader notices them and compiles by itself
within about 10 s; then press **F5** on each helper chart (step 5). `-Live` never deletes a file and never touches
`AgentBridgeHelper.cs`: if the helper changed, a file was removed, or the compile fails, close NinjaTrader and run the
normal install.

NinjaTrader inserts a "NinjaScript generated code" region into `AgentBridgeHelper.cs` when it compiles. Re-installing
overwrites that file; NinjaTrader regenerates the region at the next compile. That is expected.

### 3. Check the bridge

```powershell
powershell -ExecutionPolicy Bypass -File scripts\bridge-curl.ps1 GET /v1/status
```

`"ok":true` means the bridge is up. The access key is read from `%LOCALAPPDATA%\NT8AgentBridge\session.json`
(new at every NinjaTrader start) and is never printed.

### 4. Build and connect the MCP server

```powershell
cd <repo>\mcp-server
npm ci
npm run build
```

**Claude Desktop** — add to `claude_desktop_config.json`:

```json
{
  "mcpServers": {
    "nt8": { "command": "node", "args": ["<repo>\\mcp-server\\dist\\index.js"] }
  }
}
```

**Claude Code:**

```powershell
claude mcp add nt8 -- node <repo>\mcp-server\dist\index.js
```

Any other MCP client that runs a local stdio server works the same way.

Optional check without an agent: `npm run test:contract` (read-only) runs the contract suite against the running bridge.

## Where things live

| Path | What |
|---|---|
| `%LOCALAPPDATA%\NT8AgentBridge\session.json` | port + access key of the running bridge (deleted on clean shutdown) |
| `%LOCALAPPDATA%\NT8AgentBridge\bridge.config.json` | your settings (port, contract ceiling, session times, live switch). Edit by hand, NinjaTrader closed. |
| `%LOCALAPPDATA%\NT8AgentBridge\drawings.json`, `plans.json`, `settings-*.json` | the bridge's stores |
| `%LOCALAPPDATA%\NT8AgentBridge\logs\` | request and error log (no request bodies, no keys) |
| `%LOCALAPPDATA%\NT8AgentBridge\backups\` | install backups (NinjaTrader files, previous MCP servers), and backups made before any settings change |
| `%LOCALAPPDATA%\NT8AgentBridge\app\mcp-server\` | the MCP server installed from a release (same path for every version) |
| `%LOCALAPPDATA%\NT8AgentBridge\installed.json` | which release is installed, and when |

Set `NT8BRIDGE_DIR` to use a different folder (the AddOn, the MCP server and the scripts all honour it).

## Uninstall

A release: `install.ps1 -Uninstall` (above). From source, NinjaTrader closed:

```powershell
powershell -ExecutionPolicy Bypass -File scripts\install-addon.ps1 -Uninstall
```

Then start NinjaTrader and compile once. Remove the `nt8` entry from your MCP client. `%LOCALAPPDATA%\NT8AgentBridge\`
can be deleted by hand.


## Telegram window installation and rollback (owner only)

The complete Telegram window stack must be reviewed/merged together before **one** owner installation. It is type-checked, not run in NinjaTrader. All P-TW probes in `design/PENDING-TESTS.md` remain pending. Source installation is sufficient; changing existing MCP clients to a release layout is optional and separate.

Only install while idle: no plan armed, held or triggered, and no position/order work that could be affected by a recompile. A recompile restarts the bridge and disarms plans. Record the current known-good commit/tag and newest `backups/install-*` directory first. If the tag does not already exist, `git tag pre-tg-window` records the current checked-out commit; verify it is the known-good revision before tagging. Never use `-Force` to bypass an install guard.

For a source checkout, build before copying AddOn files:

```powershell
cd <repo>\mcp-server
npm ci
npm run build
cd ..
powershell -ExecutionPolicy Bypass -File scripts\install-addon.ps1 -Live -Wait
```

With NinjaTrader closed, omit `-Live -Wait`, then start it and compile once. For live installs, exit 0 means the bridge answered after restart; 1 means startup failed; 2 means no successful restart was detected within the wait (inspect compile diagnostics); 3 means a triggered plan refused the install. A successful exit is not acceptance of Telegram.

A built source checkout records `<data>\telegram-launch.json` pointing to the checkout's `mcp-server/dist/telegram/main.js`. An unbuilt checkout prints a build hint. A release's `install.ps1` records the stable `<data>\app\mcp-server\dist\telegram\main.js`, never the temporary extraction folder. Missing/failed optional hints do not fail the bridge install; Browse remains available. `-WhatIf` writes no hint. Existing manual program selections override discovery.

After the single installation, keep Telegram OFF while checking all existing tabs and ordinary ChatGPT/Claude MCP calls. Then follow [Telegram setup](TELEGRAM.md) and P-TW1–P-TW12. Test the idle F5/MCP coexistence probe before relying on the integration: repeated listener bind attempts or loss of MCP means keep Telegram OFF and report it. Socket-inheritance changes are a separate contingency, not part of this implementation.

If compilation/loading fails, restore the known-good tagged revision and reinstall its AddOn in the same idle window (or with NinjaTrader closed). Preserve the recorded backup for recovery. Do not debug an unverified integration during an active trading session. No installer, tag, MCP registration, live switch or owner probe is run by the coding agent.
