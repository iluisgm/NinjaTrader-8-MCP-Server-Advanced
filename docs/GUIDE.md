# Trader's guide

How to work with the NT8 Agent Bridge day to day: what to ask, what the agent can and cannot do, how plans and alerts
work, and what to do when something looks wrong. Installing: [`INSTALL.md`](INSTALL.md). Privacy:
[`PRIVACY.md`](PRIVACY.md).

DRAFT — candidate guide refresh, 2026-10-03. The execution tools and C# routes are implemented.
This task checked source only. Real order behavior needs the Playback probes in `design/PENDING-TESTS.md` §4c.

## The one rule

The agent acts on your explicit trading instruction. It may observe and advise; it never trades on its own idea.

- The opt-in `trader` profile has tools for entries, adds, trims, closes, flattening, order cancellation, stop moves,
  arming a named draft and rejecting a draft. The default `standard` profile has none; `observer` has none.
- You can arm a plan in the window or tell the trader agent to arm the exact draft revision.
- The C# checks run inside NinjaTrader. The same checks apply on every account; `allowLive` is no longer used.
- You choose the account for testing. The contract ceiling and daily-loss toggle are yours to set in Settings.

## Before you start

1. NinjaTrader 8 is running with the AddOn installed (the window title shows the bridge version).
2. Each chart the agent should use has the **Agent Bridge Helper** indicator. Without it, the agent can list the chart
   but not read or draw on it (`HELPER_MISSING`).
3. Your MCP client (Claude Code, Claude Desktop or another) has the `nt8` server registered.

Ask "what's the bridge status?" first. The answer shows the connections, how many charts are ready, and which features
this NinjaTrader build supports.

## Things you can ask

| You say | The agent uses | Works today |
|---|---|---|
| "What charts do I have open?" · "Show me the last 50 bars on the 1-minute." | `list_charts`, `get_bars` | yes |
| "What's the EMA reading now?" · "Take a screenshot of the 5-minute." | `get_indicator_values`, `screenshot_chart` | yes |
| "What's my position and open risk?" · "Any working orders?" | `get_positions`, `get_open_risk`, `get_orders` | yes (read only) |
| "Draw the 5-minute support and resistance zones." · "Delete the zones you drew." | `draw_zone`, `draw_line`, `delete_drawings` | yes |
| "Hide the zones on the 30-second chart." · "Show them again." · "Hide the price labels on those lines." | `set_drawing_display` | yes (checked on your charts 2026-10-15): hide/show on all charts or one, the price label, the border transparency. "Behind the candles" is refused until it has been tested |
| "Switch this chart to 2 minutes." · "Set the EMA on the 1m to 21." · "Apply my scalping template." | control tools | yes (not on a chart that runs a strategy) |
| "Tell me when MNQ crosses 20150." · "Alert me if a 1-minute candle closes below 20100." | `create_price_alert` | yes |
| "Short the break below 20100 with the stop above the last swing, risk 200." | `draft_plan`, `check_plan` | implemented: you arm it, or instruct the trader agent to arm it |
| "Long if the 30-second closes above the band; stop under the pullback; cover half at 1R and trail the rest." | `draft_plan` with a `manage` block | yes: one approval for the whole trade |

Deleting drawings: the agent deletes its own drawings freely. To delete **your** drawings it must first show you the
list and get a code, and you must agree in the chat.

## Direct actions with the trader agent

Name the account and action: "buy one now", "add one", "take one off", "close this position", "flatten this account",
"cancel that working order", or "move the stop to breakeven". The agent rereads position and orders for the expected state.
It must send an explicit stop and size for a new entry. The bridge invents neither; an agent's own default belongs to
that agent's instructions. `trade.defaultStopUsd` is Ultra-only and is never a default for `enter_position`.

A dollar stop with an explicit quantity covers that whole position. With risk sizing, the dollar stop gives one
contract's distance and the requested risk sizes quantity separately. A quantity above Settings' ceiling is refused;
risk sizing can reduce to the ceiling and reports the reduction. A named draft above the ceiling is refused, never cut.

The answer says what happened: **accepted** or **pending** means sent, not filled. **Completed** means the intended end
state was observed; for an entry, the fill and working stop are checked. After a timeout the agent reads the result
with the same request id and checks positions and orders. It must never create a new id and repeat an uncertain action.
A check that refuses an entry before anything is armed or sent leaves that id available for a corrected request.

Closing with no quantity cancels that instrument's working orders and closes its whole position. Flatten with no
instrument filter includes all instruments with positions or working orders in that account and disarms armed/held
plans. If closing is rejected after protective stops were cancelled, the bridge attempts to restore them. Read the
result: `STOP_RESTORED` records restoration; `UNPROTECTED` means protection could not be restored. This needs Playback verification.

While a bridge entry plan is triggered, `MANAGER_BUSY` refuses adds, trims, closes, flattening and stop changes that
would interfere with its in-flight entry and stop; cancelling its stop is also refused. Wait for the plan to end and
reread. An armed bridge management plan can also refuse direct changes to its managed stop. External strategy ownership
is not a refusal rule.

An observer is a separate session with `--profile observer` (28 tools), named `nt8-observer`. It can read and leave
silent short notices; it has no execution, disarm or pause tool. Profile selection narrows MCP tools; a scoped HTTP
observer key is not built. Notice text must meet the current plain-word rules; acronym exemptions are not implemented.

## Plans (conditional orders you authorize)

A plan says: *when this happens on this chart, enter this side, with this stop and this risk*. The life of a plan:

1. **Draft.** The agent writes it with `draft_plan`. It is not active. The agent must show it to you in plain words:
   trigger, side, stop rule, risk, expected position, expiry. Issues marked `error` must be fixed before it can be armed.
2. **Dry run.** `check_plan` shows what would happen if it triggered right now: the stop price, the quantity, the risk,
   and which checks pass. It sends nothing.
3. **Arm (your authorization).** A new or changed draft pops up in NinjaTrader with **Approve**, **Reject** and **Later**, and the
   floating Kaze announces it (each can be switched off in the Controls tab). Approve shows one confirm row and arms
   exactly the revision shown. You can also review the card in the Plans tab and click **Arm**. The card shows a revision
   and a short hash; if the plan changed after the card was drawn, Arm is refused and the card redraws. **Reject** ends a
   draft (`REJECTED_IN_WINDOW`), moves it to the Archive, and the agent sees why. With the `trader` profile,
   you can instead say "arm that draft" or "reject that draft"; a stale revision is refused.
4. **Trigger (the engine).** On a bar close of the host chart, if the condition is true, the engine runs every check
   again (connection, your position, working orders, stop side and distance, size, risk, price age). The
   first failure cancels the plan with a reason and an alert. Only if all pass does it send the entry and then the stop.

**Rules that always hold**

- Plans expire at the **16:00 New York** cutoff unless they expire earlier. Nothing arms or triggers between 16:00 and
  18:00 New York (the no-trade window), whatever your PC's time zone.
- If the data connection drops, an armed plan becomes **held**: it cannot trigger until you click **Continue** or explicitly tell the trader agent to continue it with `arm_plan`.
- If NinjaTrader or the bridge restarts, every armed plan is **disarmed**. A restart never re-arms anything.
- **Plan orders** (Controls tab) start on **dry run**: when everything passes the engine records what it *would* have
  done and sends nothing. Switched to **Sim** (the legacy label), it sends the entry and stop on the named account.
  The label does not restrict account kind (D-063).
- If a stop cannot be placed or is not accepted within 3 seconds, the filled contracts are closed at market and the plan
  fails with an alert. The bridge never leaves a plan's position without a stop on purpose.

**What a plan can say**

- **Lines, not only numbers:** any level can be an indicator line on the plan's chart, e.g. "closes above both lines of
  the band", "stop under the EMA 21", read on the closed candle (the number on your screen).
- **Two lines compared:** "the band has turned bearish" (its upper line under its lower line) can be part of the trigger.
- **Stops:** a fixed price, the high or low of the last N bars, a line, or **the last pullback**: "the low of the run of
  closes below the band", searched back at most N bars. If that run cannot be found, the plan cancels instead of guessing.
- **One approval per trade:** an entry plan can carry its own management (add, take some off, move the stop, breakeven,
  trail, exit at a time or after N bars). Your one Approve arms the whole trade; the management starts by itself when the
  entry fills. The trade keeps one stop, and an add grows that stop by what filled.
- **Playback:** on a Playback account the plan follows the replay's clock, so a replayed morning behaves like a live one.

**Ultra (Settings tab, D-060/D-061).** For speed. While **Ultra** is on, a clear request ("short 1 when the 30-second
closes below X, stop above Y") is armed by the bridge as soon as the agent drafts it, with no pop-up and no click.
- **Enter now:** "buy 1 now" fires at market at once. With no stop given, the default stop from Settings is placed
  ($150 for the whole position by default: 75 points on 1 MNQ).
- **Defaults:** 1 contract unless you say; a dollar risk sizes from the stop. The account is the one in Chart Trader
  unless you name one (or the default account in Settings).
- **Still checked on every order:** stop side and distance, your position, working orders, the daily loss limit,
  fresh prices. Ultra removes the click, not the checks.
- **Off:** your click in Settings, or ask the agent ("turn Ultra off"). It keeps your setting across restarts.
- **Said plainly:** a misheard request reaches the account with no pop-up to catch it. Every account follows
  your explicit instruction. Account kind does not gate orders (D-063).

**Stopping a plan**

- In the window: **Disarm** (any time before it triggers).
- Through the agent: ask it ("disarm that plan") and it disarms that plan in one step (D-040). Or switch **Plans** off
  in the Controls tab (or ask the agent to), which disarms every armed plan. Disarming can make you miss a trade; it
  can never open one.
- Disarming does not close a position or cancel orders that already exist. Ask the trader agent for that separate action
  or manage them in NinjaTrader.

**Managing an open position** (management plans). Ask e.g. "manage my short: cover half at 2R and trail the rest every
3 bars after 3R, exit everything at 16:00". The agent drafts a plan with `intent: "manage"` for that position; you arm
it in the window or instruct the trader agent to arm it. On each bar close of its chart it applies its rules: move the stop, breakeven, trail, scale out (the stop is resized
first), exit all. It **never loosens a stop**, it overrides an ATM's stop strategy, and it ends by itself when the position
is flat. **Trade management** (Controls tab) starts on dry run ("WOULD MOVE STOP …" in Activity); switch it to Sim to
let it act on the named account, regardless of kind. If you move the stop yourself or the position changes, the plan is **held**
until you Continue.

**Daily loss guard** (Settings → Risk limits). You turn it on or off per account. On needs a limit and watches
realized plus unrealized loss together. At the limit it blocks the account, disarms its plans, cancels working orders
and closes positions, on every account. Off keeps the saved limit, lifts the block and does nothing; no limit is needed
for trading. Settings persists the toggle. An old saved limit starts on after migration. Coordination between this
backstop and an entry plan still in flight needs the Playback probe; it is not established by this guide.

**Kaze.** The ninja in the window header (and floating on your screen, Controls → Kaze on screen) shows what the agent
is doing: reading, working, a plan drafted, a plan armed, a Sim fill, a refusal, a data problem. A picture only.
- He speaks plain English ("Drawing a zone on your chart.", then "Zone drawn."), never tool names or codes. The header
  names your client the way people say it ("KAZE · VIA CLAUDE CODE").
- Each move plays to its end and holds about 1.5 s, then fades to the next. Only a data problem, a fill or a refusal cuts
  in at once.
- A new plan is announced by what it is ("New plan: long MNQ on the 30-second chart."), never by its name or the account.

**The chart a plan was written for.** When the agent drafts a plan, the bridge records that chart's instrument and
period. If the chart changed before you arm (another period, another instrument; chart numbers can move after an
update), Arm is refused and names both charts: ask the agent to redraft. A plan drafted before this check existed must be
redrafted too.

**Timing.** Every plan card shows how long each step took: from the draft to your arm, from the bar's close to the
engine firing, to the fill, and to the stop being accepted. On a Playback account the replayed steps use replay time.

**Setup words.** "Trend", "confirmed break" or "the candle that fought the trend hardest" exist only if an adapter
provides them. Ask "what plan building blocks do I have?" (`list_plan_adapters`). The agent must not invent one. How to
write your own adapter: [`ADAPTERS.md`](ADAPTERS.md).

## Price alerts

An alert makes NinjaTrader play a sound and write to its Alerts log when price crosses a level. It fires once. It
expires at the next 16:00 New York cutoff unless you give another time (at most 7 days). It never touches orders or plans.

- `on: tick` watches every trade; `on: barClose` with a period watches closed bars only.
- A `tick` alert needs no chart. A `barClose` alert needs a chart of that instrument and period with the Helper;
  without one it waits (`watching: false`).
- The agent is not woken when an alert fires. To be told in the chat, ask it to wait for alert events.
- **Pop-up:** say "with a pop-up": a window opens in NinjaTrader and stays until you click OK.
- **A line instead of a number:** "alert me when price reaches the VWAP", "…the EMA 21", "…R1", "…the prior close", "…the
  61.8 of my fib". The agent reads the indicator's name and plot from the chart. The alert follows the line as it moves
  (it is read about 4 times a second). A line only moves inside a candle if its indicator does ("Calculate: On price
  change" in the indicator's settings); VWAP set to "On bar close" moves once per candle. A line that jumps (R1 at a new
  session, a fib you drag) does not count as reached.
- **A candle close on a line:** "alert me if a 5-minute candle closes above VWAP": a wick through the line does not count.
- **Patterns:** "alert me when price dips to the EMA, closes back above it, and then within 3 candles closes above that
  candle's high". These are judged on each closed candle and fire once. Your own setups can plug in through an adapter
  (`docs/ADAPTERS.md`).
- The **Alerts tab** in the bridge window lists active alerts (green dot = watching) and removes one with ✕. An amber
  dot says why it is not watching (e.g. the chart or indicator is gone); it waits, it does not end.

## Platform settings (queued, you approve)

The agent can **propose** a change to a setting or hot key that you allowed ("turn tooltips off", "map Ctrl+H to the
horizontal line"). Nothing changes then: the proposal waits in the bridge window's **Settings queue**, where only you
approve or reject it. Approved changes are written by `nt8bridge-apply` when you run it with NinjaTrader closed (it backs
up the files first; `--dry-run` shows what it would do). Until you choose which settings are allowed
(`design/settings-candidates.md`), the agent sees none. Settings about orders, strategies, data, logins and connections
are never on the list.

## When something looks wrong

| You see | What it means | What to do |
|---|---|---|
| `BRIDGE_UNREACHABLE` | NinjaTrader or the AddOn is not running. | Start NinjaTrader; check the Agent Bridge window is open. |
| `BRIDGE_VERSION_MISMATCH` | The MCP server and the AddOn are from different releases. | Install one release for both (`install.ps1`). |
| `HELPER_MISSING` | The chart has no Agent Bridge Helper. | Add the indicator to that chart. |
| `CHART_LOADING` | The chart is still loading bars. | Wait a moment; read tools retry once by themselves. |
| `UNSUPPORTED` | This NinjaTrader build has no known way to do it. | Nothing to fix; do it by hand. |
| A plan `cancelled` with a reason | A check failed at trigger time, e.g. `POSITION_MISMATCH`, `STOP_WRONG_SIDE`, `RISK_EXCEEDED`, `STALE_PRICE`. | Read the reason with `get_plan`; draft again if the setup is still valid. |
| A plan `held` | The data connection dropped. | Check the connection, then **Continue** or **Disarm** in the window. |
| A plan `failed` `INTERRUPTED` | NinjaTrader stopped while an entry was in flight. | **Check your position and orders in NinjaTrader now.** |
| `redacted` count in the bridge log | A field that looked like a credential was stripped. | Report it: it means a lower layer leaked (API.md §7). |

## Known limits (read before live)

- Between the entry fill and the stop being accepted, the position is briefly unprotected. If NinjaTrader dies in that
  moment, it stays unprotected. The owner must check this with the broker before live is ever considered (DESIGN Q1–Q3).
- The agent reads what the chart shows. If an indicator repaints, so does what the agent sees.
- Nothing here is trading advice. The agent can be wrong about a chart; the checks in NinjaTrader are what protect the
  account, and you authorize the action.
