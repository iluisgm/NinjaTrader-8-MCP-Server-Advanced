# Privacy note

> **DRAFT for owner review.** Written 2026-09-28 from the design (API.md §7–§8, D-007) and the code of 0.2.0. It
> describes what the software does; it is not legal advice. Items marked *read from code* were not observed running.

## In one paragraph

The NT8 Agent Bridge has **no server of its own and sends nothing to the internet.** The AddOn listens on your PC only
(`127.0.0.1`), and the MCP server talks only to it. What does leave your PC is what **your AI client** sends to its model
provider: the results of the tools the agent calls. So anything the agent can read (chart data, screenshots, account
balances, positions, orders) can reach that provider, under that provider's terms. Logins, passwords and tokens are
stripped before anything leaves NinjaTrader.

## Optional Telegram sidecar and Claude chat (D-072)

The separate notifier is opt-in and runs only when the owner sets it up and starts it. The AddOn and stdio MCP client
remain loopback-only. This additional process sends selected alert/plan/fill/connection text to Telegram's HTTPS Bot
API; group/topic members can see everything posted there. It serializes explicit fields, omits P&L/balances, and masks
observed account names in text by default. Custom text can contain other private information. Optional chart pictures
can visibly contain account data regardless of text masking. Authorized phone commands are restricted by numeric user,
chat/topic and freshness; disarm/pause need one-use confirm buttons and cannot place/change/cancel orders.

Optional AI starts off (and setup resets it off). The owner chose Claude Code subscription login, read-only MCP
observer tools, a 10000-token daily cap and a $5 monthly cost-equivalent local guard. When enabled, user text and selected
read results go to Anthropic through its installed native CLI; arbitrary custom text can still expose private information.
The child gets no shell/file tools, bridge/bot credentials or API-key fallback. Credentials stay with the native login.
Only counts/reservations are written to the private usage ledger; chat memory stays in process, and Claude session
persistence is disabled. Local cost estimates are not provider-side billing controls. See the [Telegram guide](TELEGRAM.md)
for data flow, CLI isolation, conservative reservation rules, limits and pending owner probes.

The bot token comes from `NT8_TELEGRAM_TOKEN`, or optional plaintext `botToken` in `telegram.json` outside the repo.
State, config, process lock and scheduled-run diagnostics live in the private bridge folder. Diagnostic output omits
message bodies and masks tokens; no chat history is stored. Protect that folder and revoke exposed tokens with
BotFather. Removing an autostart task does not remove configuration or messages already received by Telegram.
Type-checked, not run against real Telegram or NinjaTrader; owner probes remain pending.

## What the agent can read (and your AI provider can therefore receive)

| Tool | What it contains |
|---|---|
| `bridge_status` | NinjaTrader and bridge versions, connection names and their status, counts of charts, plans and alerts. |
| `list_charts`, `get_chart`, `get_bars`, `get_indicator_values` | Instruments, timeframes, prices, volumes, indicator names, parameters and values. |
| `screenshot_chart` | An image of the chart: **whatever is visible on it**, including panels such as Chart Trader if you show them. |
| `list_accounts` | Account **names** (a broker account name can be the account number), kind (sim/live), connection name, currency, cash value, realized and unrealized P&L. |
| `get_positions`, `get_orders`, `get_open_risk` | Your positions, working and recent orders (names, prices, quantities), stops and risk to stop. |
| `get_events` | Fills, position and order changes, bar closes, plan changes, alerts that fired. |
| Drawings, plans, alerts | What the agent or you drew, the plans and their history, the alerts. |

The bridge cannot hide single fields from the agent today. If you use a funded or live account, keep that in mind before
connecting an AI client, and prefer a Sim account while you try it.

## What never leaves NinjaTrader

Connection logins, passwords, access tokens and API keys. Three layers, each tested on its own (API.md §7):

1. The AddOn builds every answer from its own fields; it never serializes a NinjaTrader object as a whole.
2. Before an answer is sent, any key that looks like a credential (`password`, `token`, `user`, `login`, `apiKey`, …)
   is replaced with `"[REDACTED]"`, at any depth. If that ever happens, the bridge logs it as an error, because layer 1
   should have prevented it.
3. The MCP server runs the same check again on everything it receives.

The bridge never returns, logs or forwards the connection section of NinjaTrader's `Config.xml`, where those logins
live (DESIGN.md §5).

## What is stored on your PC

Everything is in **`%LOCALAPPDATA%\NT8AgentBridge\`** (or the folder in `NT8BRIDGE_DIR`). Nothing is written inside
`Documents\NinjaTrader 8`, except the AddOn's own source files, which you install with NinjaTrader closed.

| File | Content | Kept |
|---|---|---|
| `session.json` | The port and a random access key, new at each start | Deleted when NinjaTrader closes cleanly |
| `bridge.config.json` | Your settings (port, size ceiling, live switch, session times) | Until you delete it |
| `drawings.json`, `plans.json`, `alerts.json` | The agent's drawings, plans with their history, alerts | Plans: ended ones are removed after 30 days. Alerts: ended ones after 7 days. |
| `logs\bridge-YYYYMMDD.log` | Method, path, status and duration of each request, errors, plan state changes. **No request or response bodies, no query values** except `chartId`. | Files older than 30 days are deleted when the bridge starts (D-042, T-123; *read from code*). |
| `installed.json`, `backups\`, `app\` | What the installer installed, and backups of replaced files | Until uninstall (`backups\` stays) |

The window's Activity log is kept in memory only (the last 2000 lines) and is gone when NinjaTrader closes (*read from
code*).

## Who can talk to the bridge

- Only programs on your PC: it listens on `127.0.0.1`, never on the network.
- Only with the access key from `session.json`. Any program running under your Windows user can read that file, as it
  can read your other files.
- Not a web page: requests from a browser (with an `Origin` header) or with another `Host` are refused.

## No telemetry

Neither the AddOn nor the MCP server sends usage data, crash reports or update checks anywhere. The only network
connection the MCP server opens is to `127.0.0.1` (*read from code*).

## Removing everything

`install.ps1 -Uninstall` removes the AddOn, the Helper and the MCP server, and keeps your data folder. To remove
everything, delete `%LOCALAPPDATA%\NT8AgentBridge\` as well. Removing what your AI provider already received is a
question for that provider.

## Open for the owner

- Wording and scope of this note before it is published.
- *Decided 2026-09-28 (D-042):* log files older than 30 days are deleted when the bridge starts (built, T-123). The eye
  at the top right of the bridge window hides account names and dollar amounts on screen (plan cards, the Risk list,
  Activity) for screenshots and screen shares; click it again to show them. While it is on, limits cannot be edited.
  The agent still receives every value. The window shows no cash or P&L today; when it does, the eye covers them too.


## Optional Telegram window

The optional notifier sends the configured notifications and pictures to Telegram. Turning on read-only Claude chat additionally sends Telegram text and selected bridge data to Anthropic. Neither process is ordinary MCP telemetry; both are optional. See [the Telegram guide](TELEGRAM.md) for audience, picture, phone-action and AI limits.

The private data folder also holds `telegram.json` (including the bot token, destination and authorized IDs), `telegram-state.json` (cursor and phone overrides), `telegram-ai-usage.json` (usage/reservations), and the exclusive `telegram.lock`. Node owns these writes. Treat the folder as credentials-bearing: the token is a private file, without DPAPI encryption. Do not sync, share or commit it. The tab warns when its path resembles OneDrive; this check cannot detect all sync providers.

The AddOn writes `telegram-window.json`: version, master enabled flag and optional absolute Node/notifier paths only. Installers may write `telegram-launch.json`, containing the discovered notifier path. `telegram-status.json` contains protocol/versioned process/timing/queue/bridge/delivery/AI-usage metadata and public bot username; it omits bot token, destination/user IDs and trading data. Clean shutdown removes owned status; permanent token/destination errors retain a credential-free reason for the next window refresh.

Setup passes the token privately to the owned Node child on stdin; it is never placed in arguments or exported environment, and C# never opens the token-bearing config file. The password field clears after use; cancellation/unload clears the wizard's retained token reference. Runtime exceptions use fixed safe reasons; bounded child diagnostics are redacted and kept in memory, not copied to Activity. Window metadata readers permit atomic replacement/deletion by Node.

The eye masks destination/thread/user IDs displayed in the tab. It does not redact picture pixels or prevent authorized group members from seeing Telegram messages. Closing the pane leaves the notifier running; OFF or NinjaTrader shutdown stops the owned process. A separately started notifier/task must be stopped separately by its owner.
