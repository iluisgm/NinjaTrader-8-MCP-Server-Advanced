# NT8 Agent Bridge — design

Status: **design only, 2026-09-26.** Nothing is built, compiled or run. Every NinjaTrader behaviour below
marked *inferred* must be verified on a real install before code depends on it.

---

## 1. Goal

Control NinjaTrader 8 by chatting with an agent: read the market as the trader sees it, draw, change
settings, and prepare conditional order plans — **an assistant that moves through the software, not a bot
that trades.** The trader makes every trading decision.

## 2. Architecture

| Piece | Runs where | Job |
|---|---|---|
| **Bridge AddOn** (C#) | inside NinjaTrader | The only code with access to accounts, orders, bars and charts. Opens a local HTTP API on `127.0.0.1` only. Hosts the plan engine. Strips credentials from everything it returns. |
| **Chart helper** (C# indicator) | one per chart | Receives draw/read commands for its chart. Drawing from a background AddOn is awkward in NT8; a chart-hosted indicator can draw natively (`Draw.HorizontalLine`, `Draw.Rectangle`, tagged). Reports what the chart shows (indicator values, drawings). |
| **MCP server** | same PC, separate process | Translates MCP tools to bridge API calls. Holds no trading logic. |
| **Agent** | Claude Desktop / Claude Code / any MCP client | Understands the request, analyses, calls tools. |

**Not tied to Claude.** MCP is an open protocol; any MCP client can connect. The design keeps it
provider-neutral:
- **No safety in the prompt.** Every order check lives in C# (D-001), so a weaker or different model
  cannot talk its way past a limit.
- **Local-first transport:** the MCP server runs over stdio on the same PC. Some clients only accept
  *remote* MCP servers (HTTPS); supporting them means exposing the bridge beyond `127.0.0.1`, which needs
  its own security design (auth, TLS, no order surface) — see Q5.
- Quality of analysis (zones, reading structure) will differ by model; tools must return data precise
  enough that the answer does not depend on screenshots alone.

Why the helper is per chart: "the number the agent reads must be the number on the screen." Reading from
the chart itself (its bars, its indicators, its settings) avoids re-deriving values that may disagree
with what the trader sees.

## 3. Phases

| # | Phase | Touches orders? | Examples |
|---|---|---|---|
| 1 | **Read** | no | list open charts; bars for 30s/1m/2m/5m; indicator values on a chart; positions, working orders, account P&L; chart screenshot |
| 2 | **Draw** | no | draw zones / lines on a named chart; move, restyle, delete by tag; list existing drawings |
| 3 | **Control** | no | change indicator parameters, chart timeframe, templates (live); Options and hot keys (queued, §5) |
| 4 | **Plans** | **yes — armed by a human** | conditional entries, scale-ins, scale-outs, each with its stop (§4) |

Phase 1 proves the pipe with zero risk. Phase 4 is last, Sim first, and stays on Sim until it has run many times.

## 4. Plans — conditional orders the trader arms

**Flow**
1. The trader describes a scenario in chat: *"if a 1-minute candle closes below the trend and the break
   is confirmed, short with my normal risk, stop at the high of the candle that fought the trend most."*
2. The agent turns it into an exact, structured plan (trigger, side, sizing rule, stop rule, expected
   position, expiry) and sends it to the bridge as a **draft**.
3. The draft appears in NinjaTrader as a plan card. **The trader clicks Arm.** That click is the
   authorization — the trader can then walk away.
4. The plan engine (C#, deterministic) evaluates the trigger on bar close. When it is met, it computes
   the stop, sizes from risk, runs every check, submits, and disarms itself.

**Plan fields**
- **Trigger** — a rule over chart data, evaluated on bar close. Setup-specific definitions ("trend",
  "confirmed break") come from adapters, not from this repo.
- **Stop rule** — may refer to candles that do not exist yet (e.g. "extreme of the candle that pushed
  hardest against the trend and failed"). The stop *price* is computed at trigger time.
- **Sizing** — from risk: `qty = risk $ ÷ (stop distance × point value)`, using the trader's own risk
  calculator where one exists. Plus a **hard contract ceiling** (catches a tiny stop turning $70 of risk
  into 10+ contracts). The ceiling is a fat-finger guard, not a sizing rule.
- **Expected position** — `flat`, `short 1`, `long 2`… The plan fires only if the account still matches.
  This allows scale-ins/outs and blocks surprises.
- **Expiry** — a plan that never triggers dies at a set time.

**Checks at trigger time (C#, not prompt)**
- position matches expected; qty ≤ ceiling; risk ≤ plan risk
- **stop side**: the computed stop must be beyond current price by a minimum distance — otherwise the plan
  cancels itself and never enters (chosen over a delay: a delay worsens the fill and does not stop a jump)
- after the entry fills, the stop is confirmed accepted; if it is rejected, the engine flattens and alerts

**Notifications:** silent by default — status lives on the plan card; D-072 adds an optional [Telegram sidecar](../docs/TELEGRAM.md). Alert only on failure
(stop rejected, plan cancelled by a check, connection lost while armed).

## 5. Settings — live vs queued

| Kind | Where it lives | How it changes |
|---|---|---|
| **Live** — indicator parameters, chart timeframe, drawings, chart templates | running objects inside NT | through the bridge / chart helper, immediately |
| **Queued** — Tools > Options, Hot Keys | `Config.xml` (Options), `UI.xml` (hot keys) in the NT user folder | NinjaTrader reads these at start and **rewrites them on exit**, so an edit while it runs is ignored or overwritten. The agent proposes → owner approves → backup → applied with NinjaTrader closed → effective next start. |

How many Options can be changed live through a supported API is **unknown** — to be probed.

**Credentials:** `Config.xml` also stores connection logins and access tokens. The bridge must never
return, log or forward that section. Redaction happens in the bridge, before the MCP server sees anything.

## 6. NT8 traps this design depends on (already learned the hard way)

- Compare instruments by `FullName`; reference equality silently reports "flat".
- `Account.Positions` lags fills by ~250–450 ms — never act on a bare "account is flat" reading.
- `ChangeOrder` on quantity also sets a price — re-send the order's own price.
- Cancelling one OCO leg kills the sibling; the OCO id is then spent.
- Cached order prices go stale — read `Order.StopPrice`, never a local copy.
- Account realized + unrealized double-counts for a moment after a fill.
- Drawing tools are rebuilt per chart — identify them by Tag, derive state from anchors.
- Static WPF brushes must be frozen (NT windows run on different dispatcher threads).
- Historical replay re-arms per-day "once" guards — key guards on real time, not bar time.
- A standalone exe that touches NT globals runs live NT code — compile, never execute outside NT.
- Editing a `.cs` while NT runs can duplicate the generated region and load a second assembly. Exception (D-031):
  `install-addon.ps1 -Live` rewrites only changed AddOn files, never the helper; NT recompiles by itself (PROBES §P7).

## 7. Open questions

| # | Question | Status |
|---|---|---|
| Q1 | **Are stop/target orders held at the broker if NinjaTrader dies?** Expected yes once accepted — including ATM stops; the ATM *management* (breakeven, trail) is local. | **Unverified.** Check: during a normal trade, see whether the stop and target appear as working orders in the broker's own web trader. |
| Q2 | **OCO linking.** On the broker connection examined, `Config.xml` has `UseLocalOcoSimulation = true`. | **Setting confirmed; behaviour inferred from the name:** OCO cancel-the-other runs inside NT. If NT dies and the stop fills, the target may stay working and later open an unwatched opposite position. |
| Q3 | **Entry-fill → stop window.** NT submits the stop only after it sees the fill. A crash in that window leaves the entry naked. Can the broker hold a native bracket (entry + attached stop)? | Open. Critical for plans that fire unattended. |
| Q4 | Which Options / hot keys can be changed live through a supported API vs only by queued file edit? | Open. Probe BUILD-PLAN T-054. Until then, everything is queued (API.md §5.7). |
| Q5 | Transport details: HTTP vs WebSocket for events (fills, bar closes); auth token between MCP server and bridge even on localhost. | **Decided (D-013):** HTTP on 127.0.0.1, long-poll events, per-start bearer token. See `API.md` §1–2. |
| Q6 | License. | Owner's call, before any public release. Name + visibility decided (D-009). |

## 8. Price alerts (owner's request, 2026-09-28; approved D-035)

"Tell me when MNQ crosses 20150." "Alert me if a 1-minute candle closes below 20100." The agent creates, lists and removes
**price alerts** when the trader asks. NinjaTrader raises them itself: a line in its Alerts log and a sound. Wire format:
`API.md` §5.9. Tools: `TOOLS.md` §5b. Tasks: `BUILD-PLAN.md` T-090..T-093.

**What an alert can never do.** Place, change or cancel an order, or arm, trigger or feed a plan (D-001). An alert makes a
sound, writes a line and adds an `alert.triggered` event; nothing else. A plan's trigger stays the plan engine's own
condition (PLANS.md), never an alert.

**Silent by default still holds (D-006).** D-006 is about the bridge's own notifications. A price alert is one the
trader asked for, one alert per request. The agent never creates an alert on its own initiative (the tool says so).

**What an alert is (v1)**
- **Instrument + level + condition:** `crossAbove`, `crossBelow` or `cross` (either way). The level is rounded to the tick.
- **What it watches (`on`):**
  - `tick`: every trade (last price) of the instrument. Needs a live price feed for it (below).
  - `barClose`: the close of each closed bar of one period (e.g. `1 Minute`) on a chart of that instrument and period
    that has the helper. It uses the same place that already produces `bar.closed` (verified in T-036). Stored as
    instrument + period, not chartId, so it survives a chart reopen and a NinjaTrader restart.
- **One-shot.** It fires once, then it is `triggered`. Repeating alerts are a later option.
- **Expiry:** by default the next session cutoff, **16:00 New York** (the same rule as plans, D-021/D-025). The agent may
  set an earlier or later time, at most 7 days ahead.
- **Lifecycle:** `active` → `triggered` | `removed` (by the agent, or in the window) | `expired`.
- **Kept across restarts** in `alerts.json` (API.md §8). An alert costs nothing when idle and cannot trade, so unlike
  plans (disarmed on restart, PLANS.md) it resumes. If price crossed while NinjaTrader was closed, the first price
  after the restart fires it with `late: true` ("crossed while NinjaTrader was not watching").

**The cross rule** (pure C#, `core/`, tested in the cloud). With `L` the level, a price `p` is `above` (`p > L`),
`below` (`p < L`) or `at` (`p == L`). Each alert remembers `ref`, the last side seen that was not `at`.
- `crossAbove` fires when `p ≥ L` and `ref = below`. `crossBelow` fires when `p ≤ L` and `ref = above`. `cross`: either.
- After each price that is not `at`, `ref` becomes its side.
- At creation `ref` comes from the current price (the instrument's last price for `tick`, the last closed bar's close
  for `barClose`), so the very next price can fire it. If no price is known yet, the first price only sets `ref`.
- An alert created when price is already past the level (e.g. `crossAbove` with price above) does **not** fire at
  once: it waits for a real cross, and the create call returns the note `PRICE_ALREADY_ABOVE` / `PRICE_ALREADY_BELOW`
  so the agent can tell the trader.
- `barClose`: a bar is evaluated once. Two charts with the same instrument and period give the same bar; only a bar newer
  than the last one evaluated counts.

**Where it runs.** The alert book lives in the AddOn (logic in `core/`). Prices come from the charts:
- `barClose`: from the helpers' bar-close path (exists).
- `tick`: an AddOn-level market-data subscription per instrument that needs no chart (PROBES §P11 feed B, chosen in
  T-090, built in T-093). A tick alert is therefore always `watching`.
- An alert whose instrument (and period) no chart feeds is still `active` but `watching: false`; it fires once a feed
  appears. The create call returns the note `NO_PRICE_SOURCE`.

**How it is raised.** `NinjaTrader.NinjaScript.Alert.AlertCallback` from the AddOn, no indicator needed (verified in
T-090: a line in the Alerts log and a sound; the log's Source column reads "NinjaScript"). Each raise gets a unique id,
so NinjaTrader's rearm never suppresses one. `sound: false` passes no sound file (*inferred* silent). Plus an
`alert.triggered` event and an ALERT line in the bridge window.

**The agent is not woken up.** MCP has no push. The trader hears NinjaTrader. The agent learns of it only when it calls
`get_events` (for example waiting with `types: ["alert.triggered"]`), so "tell me when…" means NinjaTrader tells the
trader. The tool description says this.

**NinjaTrader's built-in alerts** (the Alerts window, chart "Alerts…" conditions): whether code can create, list or remove
them is **unknown** (probe T-090). If it can, a later option is to create real NinjaTrader alerts that the trader can
see and edit in NinjaTrader's own UI. v1 uses the bridge's own alert book either way: it is fully ours and testable here.

**Later, not v1:** repeating alerts; zone alerts (price enters or leaves a drawn zone, by tag); alerts on an indicator value
("price touches the EMA"); choice of sound file.

**Approved as one decision (D-035, 2026-09-28):** (1) the v1 scope above; (2) alerts never touch orders or plans;
(3) the agent creates alerts only when the trader asks; (4) alerts survive a restart with the `late` flag, where plans
do not.

## 9. Money-safety controls (DECIDED 2026-09-28: D-039, D-040, D-041; not built)

Two controls, decided by the owner on 2026-09-28 (BUILD-PLAN T-119, T-120). The first part never sends, changes or cancels
an order. The second part is the **one exception** to D-001's "nothing auto-acts" (D-041): it closes positions when the
owner's daily loss limit is hit.

### 9.1 Two switches: Agent and Plans (T-119, D-039, D-040)

Both switches sit at the top of a new **Controls** tab in the bridge window; Settings → Risk (§9.2) sits below them.

| Switch | Off means | Agent may turn it off | Turned on by |
|---|---|---|---|
| **Agent** (master) | No communication: every agent route, reads included, answers `423 AGENT_PAUSED`. **Also turns Plans off.** | Yes, `pause_agent`, one step | The trader's click in the window only |
| **Plans** (execution) | Every `armed` and `held` plan on every account → `disarmed` `DISARMED_ALL`; Arm and Continue refused (window shows why). Reads, drawings, settings, drafts, checks and alerts keep working. | Yes, `disarm_all_plans`, one step | The trader's click in the window only |

- **Agent off.** The AddOn's router checks the switch before any handler runs. Only `GET /v1/status` (with
  `switches.agent: false`) and the two "off" routes still answer, so that the MCP server can tell the AI once: "The trader turned the agent off in the NinjaTrader
  window." While off, the MCP server lists no tools but `bridge_status`, to save tokens; it sends `tools/list_changed`
  when the switch changes. *Verified 2026-09-28 for Claude Code:* it re-reads the list (every `nt8` tool but
  `bridge_status` disappeared after `pause_agent`). The server learns that the trader switched on at its next bridge
  call, so the tools come back after one `bridge_status`. *Unverified:* Claude Desktop; if it does not re-read, every
  tool answers the paused error. A unit test walks the route table so no new route can skip
  the check.
- **Plans off.** `PlanStore.DisarmAll(reason, now)` in the core (one lock, testable here); the switch only calls it.
  `triggered` plans are not touched: their entry may already be at the broker and the engine must still place the stop
  (PLANS.md §5.2 F1–F5).
- **Turning on is the trader's call.** Turning the Agent back on leaves Plans off until the trader turns them on too.
  Plans cannot be turned on while the Agent is off (checked in the core, not only by the button). No route turns a
  switch on: `resume`, `enable` and `unpause` join the forbidden route segments of API.md §10.
- **Both switches keep their state across a NinjaTrader restart** (a small window-state file, not `bridge.config.json`,
  which the API never writes). First start (no file): both on. A file that cannot be read: both **off**, and an error
  in the log. The window's Activity log records each change and who made it (window or agent).
- **No confirm dialog, no keyboard shortcut** (owner, O-1, O-2).
- **Look (D-043).** Each switch is an on/off pill. While the Agent is off the Plans row is dimmed and shows a lock chip
  instead of its pill. Settings → Risk lists only accounts with a limit, plus an "Add account…" drop list.
- **One plan (D-040).** `disarm_plan` disarms one plan in one call when the trader asks; it replaces the request/confirm
  pair of D-019 (T-121).
- Neither switch ever sends, changes or cancels an order.

### 9.2 Daily loss limit per account (T-120, D-041)

**The limit.** USD, per account, set by the trader in the window's Settings → Risk and changeable at any time. Never
writable through the API or by the agent; the agent can read it. **No limit set = no limit**, on Sim and on live.

**The loss.** Realized plus unrealized P&L of the whole account for the current session, manual trades included. The
session is the plans' clock (D-021, D-025): 18:00 to 16:00 New York time, whatever the PC's time zone. Profits give room
back: after −$250 realized and +$250, the room is the full limit again.

**Example (limit $500).** −$250 realized, then a trade risking $300: the moment its unrealized reaches −$250, the loss is
$500 and the account is blocked. The trade is closed there, not at −$300.

**When the loss reaches the limit** (all in C#, inside NinjaTrader, whatever the two switches say):
1. The account is **blocked until the next session** (18:00 New York).
2. Every `armed` and `held` plan on it → `disarmed` `DAILY_LOSS_LIMIT`; Arm refused on it.
3. **Every working order on the account is cancelled and every position closed at market.** The final loss can be
   somewhat above the limit (slippage); the owner accepts that.
4. One alert, and the window shows the account as blocked.
5. A position opened on a blocked account later in the same session is closed too. **Better:** a new order on a blocked
   account is stopped before it fills, so it costs no commission. *Unverified* whether an AddOn can do that for a
   manual order (a market order may fill before anything reacts); T-122 checks it. Closing stays the fallback.

**Before it is hit.**
- **Arm (new A8)** is refused if the plan's `maxRiskUsd` is more than the room left (limit − loss). **Trigger (new T16,
  after T13)**: the same test with the plan's computed risk; failure cancels the plan with `DAILY_LOSS_LIMIT` and an
  alert, like every other trigger check.
- `GET /v1/status` and `get_open_risk` gain, per account, `dailyLoss: { limitUsd, lossUsd, roomUsd, blocked,
  sessionStart }`. `check_plan` shows A8/T16. The window shows the room left on each account.

**Defaults, until the owner says otherwise.**
- **Unknown P&L** (value missing, connection down, probe not passed): blocks entries and raises an alert, but closes
  nothing. A close must never run on a number the bridge cannot read.
- **Raising the limit after the block** does not lift it before the next session.
- **Room never exceeds the limit** (Claude's default, 2026-09-29, T-120 core): a session in profit has the full limit as
  room, not more. An account with no limit raises no alerts; a limit that is not a valid amount (≤ 0, e.g. a hand-edited
  file) never blocks or closes anything and refuses entries on that account.

**Limits of the guard (accepted by the owner).** It only works while NinjaTrader and the bridge run and the connection is
up. It is a backup to the trader's own stop losses, not the main protection.

**Before building (T-122, PC probe).** *Unverified:* which NinjaTrader account values give session realized and
unrealized P&L, and when they reset. Also whether NinjaTrader's own risk settings or the broker offer an automatic
daily-loss liquidation; a broker-side one runs even with the PC off and may be the better first line. Whether an
AddOn can cancel an order while it is still Submitted, and whether NinjaTrader or the broker can lock an account.

**Where it lives.** A pure core class `DailyLossGuard` (session start, loss, room, blocked, latch), tested here on shared
vectors: session boundary at 18:00 in summer and winter time, unknown P&L, room exactly equal to the risk, loss
recovering after the block (stays blocked). The AddOn feeds it account values and does the closing. The closing is an
order feature: it ships last, runs on Sim many times first, and reaches live only when the owner switches it on (Rule 3).
