# NinjaTrader 8 MCP Server Advanced

[![CI](https://github.com/iluisgm/NinjaTrader-8-MCP-Server-Advanced/actions/workflows/ci.yml/badge.svg)](https://github.com/iluisgm/NinjaTrader-8-MCP-Server-Advanced/actions/workflows/ci.yml)
![Version](https://img.shields.io/badge/version-0.3.0%20pre--release-orange)
![Platform](https://img.shields.io/badge/platform-NinjaTrader%208%20on%20Windows-1f6feb)
![C#](https://img.shields.io/badge/C%23-.NET%204.8%20%2B%20net8.0-512BD4?logo=dotnet&logoColor=white)
![TypeScript](https://img.shields.io/badge/TypeScript-MCP%20server-3178C6?logo=typescript&logoColor=white)

Operate NinjaTrader 8 by talking to an AI agent.

Inside the code it is called **NT8 Agent Bridge**.

An MCP server connects Claude, or any other MCP client, to a running NinjaTrader 8. The agent can read your
charts, draw on them, change indicator and chart settings, set alerts and draft conditional order plans. Every
order check runs in C# inside NinjaTrader, never in a prompt, and no order goes out unless you asked for it.

## Why I built it

I trade micro futures on NinjaTrader 8. During a session I kept doing the same chores by hand: redrawing support and
resistance zones, switching chart periods, setting alerts, checking open risk. I wanted to say those things in plain
words and have them done on my real charts, without handing a chatbot the keys to my account. This project is the
answer to that: the agent drives the software, and the safety rules live in code that the agent cannot talk its way
around.

## What you can ask

| You say | What happens |
|---|---|
| "What charts do I have open? Show me the last 50 bars on the 1-minute." | Reads charts, bars and indicator values |
| "Take a screenshot of the 5-minute." | Returns a chart picture to the agent |
| "What's my position and open risk?" | Reads positions, working orders and open risk |
| "Draw the 5-minute support and resistance zones." | Draws zones, lines or any of 14 NinjaTrader drawing tools |
| "Switch this chart to 2 minutes. Set the EMA on the 1m to 21." | Changes chart period and indicator parameters |
| "Alert me if a 1-minute candle closes below 20100." | Creates a price or condition alert in NinjaTrader's Alerts log |
| "Short the break below 20100, stop above the last swing, risk 200." | Drafts a plan. You arm it, and C# code executes it |

## How it works

```mermaid
flowchart TD
    A["AI agent<br/>Claude Code, Claude Desktop or any MCP client"] -->|MCP over stdio| B["MCP server<br/>TypeScript, runs on the same PC"]
    B -->|HTTP on 127.0.0.1 only| C["Bridge AddOn inside NinjaTrader 8<br/>accounts, charts, alerts, plan engine, order checks"]
    C --> D["Chart helper<br/>one small indicator per chart, reads and draws"]
    C -.->|optional| E["Telegram notifier<br/>fills, chart pictures, phone commands"]
```

- **Core (C#, `core/`):** plan parser, state machine, risk math, alert book and protocol, with no NinjaTrader
  reference so it can be unit-tested anywhere. Builds for .NET Framework 4.8 (NinjaTrader) and net8.0.
- **AddOn (C#, `addon/`):** the bridge window, the local HTTP server and the chart helper. Installed into
  NinjaTrader as source.
- **MCP server (TypeScript, `mcp-server/`):** the tools the agent sees, input validation with zod, a fake bridge for
  tests, and the optional Telegram notifier.
- **Shared test vectors (`shared/vectors/`):** the same cases run against the C# core and the TypeScript server, so
  both sides agree on the wire format.

## Safety by design

The agent is an assistant, not a trading bot. It never trades on its own idea.

- **Three tool profiles.** `standard` (the default, 41 tools) has no tool that sends an order. `trader` (52 tools)
  adds nine execution tools and must be switched on by the trader. `observer` (28 tools) is a read-and-draft
  allow-list for a second, watch-only session.
- **Orders only on an explicit instruction.** An entry, close, flatten or stop move happens only when the trader's
  own words name that action. Plans are drafted by the agent and armed by the trader, with one approval covering the
  whole trade.
- **Checks in code, in one place.** Every order goes through a single C# gateway inside NinjaTrader, with the same
  checks in the same order for every tool: contract ceiling, a daily loss guard, a request ledger so an uncertain
  order is never sent twice, and outcome states that tell "submitted" apart from "filled".
- **Kill switches in the window.** Agent, Plans and Orders switches. The agent can switch them off, never on.
- **Credentials never reach the agent.** The bridge strips connection logins and tokens before anything leaves
  NinjaTrader, and the HTTP server listens on loopback only.

## Status

Pre-release. The latest tagged version is 0.3.0; `main` carries more work, listed under Unreleased in the
[changelog](CHANGELOG.md).

| Area | State |
|---|---|
| Read: charts, bars, indicators, screenshots, accounts, positions, orders, events | Working in NinjaTrader on Sim |
| Draw: zones, lines, 14 drawing tools, update, hide and delete | Working in NinjaTrader on Sim |
| Control: indicator parameters and visibility, chart period | Working on Sim, except charts that run a strategy |
| Alerts: price, moving line (VWAP, EMA, pivots) and pattern alerts | Working in NinjaTrader on Sim |
| Order plans: draft, check, arm, manage the trade | Working on Sim |
| Direct trade tools (trader profile) | Built and tested in code; Playback checks still open |
| Telegram window and phone commands | Built and type-checked; owner checks still open |

Open checks are tracked in [`design/PENDING-TESTS.md`](design/PENDING-TESTS.md).

## Install

Requires Windows, NinjaTrader 8 and Node.js 20 or later.

1. Get the release zip from the **Artifacts** of the latest green [CI run](../../actions/workflows/ci.yml), or build it
   with `bash scripts/package-release.sh`, and check it against its `.sha256` file.
2. Close NinjaTrader, extract the zip and run:

   ```powershell
   powershell -ExecutionPolicy Bypass -File .\install.ps1 -WhatIf
   powershell -ExecutionPolicy Bypass -File .\install.ps1 -RegisterClaudeCode
   ```

3. Start NinjaTrader, compile once (NinjaScript Editor, F5), open the Agent Bridge window and add the
   Agent Bridge Helper indicator to the charts the agent should use.

The installer verifies every file, backs up what it replaces, handles upgrades and uninstalls, and never edits
Claude Desktop's config on its own. Full steps, including setup from source: [`docs/INSTALL.md`](docs/INSTALL.md).
Day-to-day use: [`docs/GUIDE.md`](docs/GUIDE.md). What is stored and what leaves your PC:
[`docs/PRIVACY.md`](docs/PRIVACY.md).

## Development

```bash
dotnet build core/AgentBridge.Core.csproj -c Release   # net48 + net8.0, warnings are errors
dotnet test core/tests
cd mcp-server && npm ci && npm run typecheck && npm test
CONTRACT_USE_FAKE=1 CONTRACT_ALLOW_WRITES=1 npm run test:contract   # against the in-process fake bridge
```

That is 3,107 automated tests: 1,575 for the C# core, 1,443 unit tests and 89 contract tests for the MCP server.
CI runs all of this on every push, plus a secret scan of the whole history and a check that the core never
references NinjaTrader. The AddOn compiles only inside NinjaTrader; its checks are walk-throughs on a Sim account.

## How it was built

Design first, then code. The [`design/`](design) folder holds the spec, the tool catalog, the HTTP API, the
acceptance gates and a log of 74 dated decisions with the reason for each. Questions about how NinjaTrader actually
behaves were settled with small probes on the real platform before any feature relied on them.

I built it over two months, from September 2026, by directing AI coding agents (Claude Code and OpenAI Codex): I
set the requirements and the safety rules, reviewed every change, and ran the acceptance checks on my own
NinjaTrader. About 44,000 lines of C# and 20,000 lines of TypeScript. This public repo is a snapshot of my private working repo,
where it took 513 commits on `main`.

## Disclaimer

Trading futures carries real risk of loss. This software is provided as is, with no warranty, and nothing in it is
trading advice. The agent can misread a chart; you authorize every action and you are responsible for your account.
Test on a Sim or Playback account first. Not affiliated with or endorsed by NinjaTrader.

## License

No license is granted. The code is public so it can be read and reviewed; all rights are reserved, and it may not be
copied, modified or redistributed without my written permission. If you would like to use it, ask me.
