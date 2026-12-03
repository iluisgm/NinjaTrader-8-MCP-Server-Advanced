# Acceptance: results on the owner's PC

Pass/fail lines for the acceptance steps of `BUILD-PLAN.md` that need NinjaTrader. NinjaTrader versions, route and
element names, ✔/✘ only. **No account names, numbers, P&L, order ids or screenshots** (CLAUDE.md RULE 1).

---

## Redaction audit (T-037, D-007)

**Date:** 2026-09-27 · **NinjaTrader:** 8.1.8.2 · bridge 0.1.0, one data connection plus Sim accounts.

1. **Credential grep ✔ PASS.** `Select-String` over every file under `addon\` for
   `Connection\.Options|\.Password|\.UserName|Config\.xml` → **0 hits**. Wider check: the only reads of a connection's
   `Options` are `Options.Name` (the display name, allowed by D-007) in `StatusHandler.cs`, `AccountsHandler.cs` and
   `EventSources.cs`; nothing else from `Options` is read.
2. **Only our DTOs reach JSON ✔ PASS.** No generic serializer in the AddOn (`JsonConvert`, `JavaScriptSerializer`,
   `DataContract`, `XmlSerializer`: none). Every response is built field by field from core wire classes
   (`StatusWire`, `ChartInfo`, `ChartState`, `BarsResponse`, `IndicatorValues`, `ScreenshotWire`, `InstrumentInfo`,
   `AccountWire`, `EventsWire` + the event objects in `EventSources.cs`). NinjaTrader enums go out as `ToString()`
   names only. The one reflection is `IndicatorReader` over an indicator's `[NinjaScriptProperty]` parameters; a
   parameter whose name looks like a secret (`pass|pwd|secret|token|api key|access key|license|serial|user|login|
   e-mail|credential|auth`) is sent as `"[REDACTED]"`, read-only (T-033).
3. **`meta.redacted` absent on every GET route ✔ PASS.** All 13 GET routes of phase 1 (status, charts, chart state,
   chart bars, indicator values, screenshot, bars via BarsRequest, instrument, accounts, positions, orders with
   `state=all`, risk, events from seq 0) answered 200 with `meta.redacted` absent, with ready helpers on screen.
   Full contract suite against the real bridge: 23/23.

---

## G1 (T-039)

**Date:** 2026-09-27, after the 18:00 ET open · **NinjaTrader:** 8.1.8.2 with live data · **Client:** Claude Code with the
`nt8` MCP server (user scope) · **Account under test:** Sim101, one manual short, no stop (on purpose).

| Question | Tools called | Result against the screen |
|---|---|---|
| UC2 "Read my 1m, 2m and 5m MNQ charts: what's the structure, and where is price against my indicators?" | `bridge_status`, `list_charts`, `get_chart` ×3, `get_bars` ×3, `get_indicator_values` ×3 | **PASS** (owner): structure since the open and the indicator readings per timeframe matched the charts. It named the one 1m chart without a helper. |
| UC5 "What's my open risk right now? What orders are working, and where is my stop?" | `list_accounts`, `get_positions`, `get_orders`, `get_open_risk` | **PASS**: the position, no working orders, and no stop, flagged UNPROTECTED; it said a stop is the trader's click (the bridge cannot place orders). |

17 bridge requests in total, all `GET`, all `200`; no `meta.redacted`. **G1 accepted by the owner on 2026-09-27.**

---

## G2 (T-043)

**Date:** 2026-09-27, evening session (live data, then disconnected) · **NinjaTrader:** 8.1.8.2 · **Client:** Claude Code
with the `nt8` MCP server · the owner ran the steps in two agent sessions, with their own wording.

| Step | Tools called | Result |
|---|---|---|
| Draw the support/resistance zones on the 5-minute chart | `list_charts`, `get_bars`, `draw_zone` ×6 | **PASS** (owner): 3 resistance + 3 support zones at sensible levels |
| Show them on every chart | `delete_drawings`, `draw_zone` ×6 (`scope: instrument`) | **PASS**: redrawn instrument-wide, checked with its own `screenshot_chart` |
| Make each zone 10 points wide and light blue | `update_drawing` ×6 | **PASS** (owner) |
| A horizontal line at a price | `draw_line` | **PASS**: drawn at 30805 |
| A vertical line at a time | — | **not possible then**: v1 had zone / hline / hray only. Added the same evening as `draw_tool` (D-034) |
| Risk/reward from entry, EMA stop and 1:2 target | `get_chart`, `get_indicator_values`, `draw_zone` ×2, `draw_line` | **PASS** as an approximation (the native Risk-Reward tool came with D-034) |
| Remove all drawings | `list_drawings` ×2, `delete_drawings` | **PASS**: only its own zones deleted; the indicators' hundreds of drawings untouched |
| Hand drawings (restyle, move, delete with the two-step code) | bridge routes, same code path | **PASS** on the real bridge (T-042); the owner's own `update_drawing` step not repeated |

Found and fixed during G2: a closed chart's drawings were described as "gone" (they belong to instrument + timeframe;
descriptions fixed, closed chart → `CHART_NOT_FOUND`); zones ending a year ahead lagged 30-second charts (now
`RegionHighlightY`; owner: smooth). **G2 accepted by the owner on 2026-09-27** ("seems fine… good job").

---

## G4 (T-078): dry-run soak

**Date:** 2026-09-28, evening session (live data) · **NinjaTrader:** 8.1.8.2 · **Build:** 0.3.0 + T-076/T-077 (dry engine,
`PlanEngine.DryRun = true`, no order code) · **Account:** a Sim account · **Host chart:** 1 Minute · **Adapter:** `sample`.
The agent drafted each plan; the owner armed each one with the card's Arm → confirm. For every decision Claude recomputed
the condition, stop, size and risk from the chart's own bars (`get_bars`) and compared them with the engine's result.

| Plan | Side · trigger · stop rule | Engine decision | Condition | Stop | Size / risk | Sent |
|---|---|---|---|---|---|---|
| dry test | long · close > SMA20 · lowest low of last 5 −1 tick | would enter | ✔ | ✔ | ✔ (capped by ceiling) | nothing ✔ |
| G4 #1 | long · close > SMA10 · trigger-bar low −1 tick | would enter | ✔ | ✔ | ✔ (capped) | nothing ✔ |
| G4 #2 | short · close < SMA10 · highest high of last 3 +2 ticks | would enter | ✔ | ✔ | ✔ (capped) | nothing ✔ |
| G4 #3 | long · close > SMA20 · prior bar's low, 0 ticks | would enter | ✔ | ✔ | ✔ (capped) | nothing ✔ |
| G4 #4 | short · close < SMA20 · fixed price | would enter | ✔ | ✔ | ✔ (capped) | nothing ✔ |
| G4 #5 | long · close > SMA5 · lowest low of last 10 −1 tick | would enter | ✔ | ✔ | ✔ (capped) | nothing ✔ |
| G4 #6 | long · close > agent zone top · fixed far stop, small risk | cancelled `SETUP_OVERSIZED` | ✔ | ✔ | T11 fails as expected ✔ | nothing ✔ |
| G4 #7 | long · close > agent zone top · trigger-bar low, min 200 ticks | cancelled `STOP_TOO_CLOSE` | ✔ | ✔ | T9 fails as expected ✔ | nothing ✔ |
| G4 #8 | long · close > agent zone top · zone bottom −2 ticks (drawing level) | would enter | ✔ | ✔ | ✔ (capped) | nothing ✔ |
| G4 #9 | short · close < SMA10 · highest high of last 5 +1 tick | waited 3 bars (condition false), then would enter | ✔ | ✔ | ✔ (capped) | nothing ✔ |

Also on the real bridge the same evening (BUILD-PLAN T-077): Plans off disarms an armed plan; Arm refused while Plans are
off; disarm from the card; the agent's one-step disarm; restart → `disarmed BRIDGE_RESTARTED`; data drop →
`held DATA_DROPPED`, Continue after reconnecting. No skipped bars (0 STALE_BAR). Sim account: 0 orders and 0 positions
from the plan work. Not yet covered: expiry at the 16:00 cutoff and a second session. **G4 accepted by the owner on 2026-09-29** (D-050); the 16:00 expiry check stays a later test.

## T-079 / T-088: orders on Sim (G5 evidence, in progress)

Plan orders switched to SIM by the owner in the window; Trade management left on DRY RUN. Sim account, live data,
MNQ, 1 contract ceiling. Checked through the bridge (`get_plan`, `get_positions`, `get_orders`, `bridge_status`).

| # (PENDING-TESTS) | Test | Result |
|---|---|---|
| 1.1 | Long entry, market, bar-extreme stop | **PASS** 2026-09-29 night: armed → triggered on the next bar close → filled ~0.3 s later; sell stop `AB:<id>:S` working at the plan's stop price and qty 1; card `filled`; only that stop working |
| 1.1 (again) | Long entry, `close above` a fixed level on a 30-second chart, stop = lowest low of the last 12 bars | **PASS** 2026-09-29 night: armed ~17 min, fired on the first close above the level, filled ~0.3 s later, stop `AB:<id>:S` at the plan's price and qty; position later closed flat, no order left |
| 1.16 (part) | Ceiling | **PASS**: risk allowed 10 contracts, sent 1 (`cappedFrom`) |
| 6.5 | Management plan armed, position goes flat | **PASS**: the stop filled on Sim; the management plan (dry, its `after` level never reached, no actions) ended `completed POSITION_FLAT` on the next 30-second bar; no order left working |
| 1.2 | Short entry, trigger = 30-second close below **both** band plots (T-134 indicator levels), fixed stop at the uptrend's high | **PASS** 2026-09-30 00:48: armed while the trigger was false (one tick away), fired on the first close below both plots, filled ~0.3 s later, buy stop `AB:<id>:S` working at the plan's price and qty 1, only that order working. Also T-134's armed part on a short. Owner's remark: the band's own lines had not crossed yet (the plan language compares closes to lines, not line to line; see `design/ideas/line-cross.md`) |
| 1.1 (again) + 1.3 (part) | Entry long 1, then a scale-in armed after the fill (fixed 2, ceiling 1 → 1) | **PASS** 2026-09-30 01:34/01:40: entry filled with its stop; scale-in fired on the next 1-minute close after its arm, filled, its own stop at the position's stop price; the two stops covered the position exactly |
| (found) | Entry and scale-in armed together | cancelled `BUSY` on the same bar (T4), nothing sent: each plan fires on the next close after its own arm |
| 1.4 (after a scale-in) | Scale-out with parent = the entry plan, position has two plan stops | refused as designed in `check_plan` (`T15 STOP_NOT_OWNED`), nothing sent; gap noted in `design/ideas/one-approval-trades.md` |
| T-120 (part) | Daily loss watch sees a Sim loss | **PASS**: the account's loss and room updated after the stop fill; not blocked (far from the limit) |

Seen, not a failure: the trigger fired ~2 s before the bar's stamped close time, and T14 reads the last price as ~−2 s
old: the PC clock is ~2 s behind the data feed (*inferred*). The realised loss was 2 ticks more than the plan's risk
because the market entry filled 2 ticks above the reference price (slippage on a market order).

## T-134: indicator levels in plans (D-051, in progress)

2026-09-29, 23:38–23:41 New York, real bridge, live data, 30-second chart, Sim account. `check_plan` only (a dry run: no
plan stored, nothing sent). Compared with `get_indicator_values` on the same closed bar.

| Test | Result |
|---|---|
| Trigger "close above both plots of a band" (`all`, one `close` per plot) | **PASS**: both notes show each plot's value of the judged bar, rounded to the tick (PLANS.md §3.2) |
| Trigger "close above EMA" with `params {Period: 8}` matching the chart's EMA | **PASS**: note shows the EMA value of that bar |
| Stop `price: {indicator, plot, offsetTicks: −4}` | **PASS**: stop = the plot's value rounded to the tick − 4 ticks; size and risk follow |
| Wrong plot name / params that match no indicator on the chart / unknown indicator | **PASS** on the bridge: `condition.value null`, `error LEVEL_MISSING …`, `wouldEnter false`. **FAIL through MCP** before the fix: `check_plan`'s output schema only allowed a boolean `value`, so the agent got a validation error instead of the reason. Fixed (`mcp-server/src/tools/outputs.ts`, unit test); the running server picks it up after a Claude Code restart |
| Armed plan triggers on the first close above both plots | not run yet (needs the owner's Arm) |

Note: for params that match no indicator the reason reads `INDICATOR_NOT_FOUND`, not "no EMA with those parameters"
(correct, could be clearer).

## T-135: stop at the last pullback (D-052, in progress)

2026-09-30, ~00:07 New York, real bridge after `-Live -Wait` (exit 0), live data, 1-minute chart, Sim account, run
condition "close below / above EMA". `POST /v1/plans/check` directly (the MCP server's schema updates after a Claude
Code restart): a dry run, nothing stored or sent. Claude recomputed each run from `get_bars` + `get_indicator_values`.

| Test | Result |
|---|---|
| Long, `within: 120`: run of closes below the line | **PASS**: T8 named a 3-bar run and its lowest-low bar; both match the chart's bars and EMA; stop = that low − 1 tick |
| Short, `within: 120`: run of closes above the line | **PASS**: 2-bar run; the highest high was on a bar **after** the run (included, as decided); matches the chart |
| `within: 1`, the bar before the trigger not in a run | **PASS**: T8 fails `STOP_UNRESOLVED` with the reason |
| Adapter inside the run condition | **PASS**: 400, `BAD_VALUE stop.bar.extreme_of_run`, nothing saved |
| Armed on the 30-second band plan | not run yet (needs the owner's Arm) |

## T-136: two lines compared (D-055, in progress)

Real bridge after the `-Live -Wait` installs of 2026-09-30 01:01 and 01:03 (exit 0), checked over HTTP (`POST /v1/plans/check`;
the MCP tools needed a Claude Code restart). 1-minute chart, EMA and VWAP.

| Check | Result |
|---|---|
| `all[ line EMA below VWAP, line EMA above VWAP ]` | **PASS**: each leaf judged on the closed bar with both unrounded values in the note (≤ 4 decimals); exactly one true; whole condition false |
| Two fixed prices | **PASS**: 400 `INVALID_ARGUMENT`, `BAD_VALUE trigger.condition`, nothing saved |
| Open Sim position's protective stop across both recompiles | **PASS**: still working at the plan's price |
| `extreme_of_run: { line upper above lower }` (short's stop at the top of the last bullish run), 30-second chart | **PASS** 2026-09-30 01:12: T8 named the bullish run and its highest-high bar; that bar is the high the owner had picked by eye for p_0033's stop; the stop sat 1 tick above it |
| Same with `within` shorter than the run | **PASS**: `STOP_UNRESOLVED` (the run's start is outside the window), nothing would be sent |
| Armed run (PENDING-TESTS 1.21) | pending: the owner's run (needs the band bullish again at arm time) |

## D-056 B + C: Reject, new-plan pop-up, Kaze's bubble (in progress)

Installed 2026-09-30 01:50 (B) and 01:53 (C) with `-Live -Wait`, exit 0. Checked by screenshot (NinjaTrader is view-only
for the session).

| Check | Result |
|---|---|
| A new draft (p_0040) pops up: NEW PLAN, SIM tag, trigger / entry / stop / size / expiry, Approve… / Reject / Later | **PASS** 01:53 |
| The agent replaces it (r2): the pop-up shows r2 | **PASS** 01:54 |
| Kaze's bubble: "New plan: <name>. Click to review." | **PASS** 01:54 (text cut at the screen's right edge: cosmetic, fix queued) |
| Reject from the pop-up / the card → `cancelled REJECTED_IN_WINDOW`, Archive, no alert | pending: the owner's click |
| Approve → confirm row → armed exactly r/hash shown | **PASS** 02:08: p_0040 armed at r2, the revision shown |

## T-137: one approval per trade (D-056 A, in progress)

Installed 2026-09-30 02:13 with `-Live -Wait`, exit 0 (NinjaTrader compiled it). Sim101, Plan orders and Trade management
on SIM, `maxQtyCeiling` still 1.

| Check | Result |
|---|---|
| The one plan (entry + manage: +2 after 1 bar, −1 after 2, out after 3) drafted and checked over HTTP; card and pop-up show "Then" rules | **PASS** 02:13 |
| One click: entry fills with its stop; its management plan created and armed `trade:<entry>` ~1 s after the fill, no second click | **PASS** 02:14 |
| The entry's stop hit before bar 1 → the management ends `completed POSITION_FLAT` at the next close, nothing else sent | **PASS** 02:14:34 / 02:15:00 |
| Scale-in grows the stop; scale-out resizes then sells; exit_all | pending: rerun with a wider stop and `maxQtyCeiling` 3 |
| Found | reopening the pop-up for a plan that is no longer a draft threw (harmless, logged); fixed |

