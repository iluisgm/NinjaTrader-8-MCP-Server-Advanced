# Moving-level alerts (proposal, 2026-09-28)

Status: **DECIDED (D-046, 2026-09-28)**; owner's answers in §7. Nothing is built yet (tasks T-124–T-128).

## 1. What the owner wants

"Alert me when price reaches the VWAP, with a pop-up", and the same for an EMA, pivots (PP, R1, S1, …), prior-day
levels (prior close, …), fibonacci levels and other lines on the chart. Today an alert watches **one fixed number**
(D-035); these levels **move** (VWAP, EMA) or **change each session** (pivots, prior-day levels).

## 2. What already exists (verified 2026-09-28 on the owner's 5 Minute chart, `get_chart`)

- The bridge reads any indicator's plots by name on a chart with the helper: e.g. `VWAP` (plot `PlotVWAP` and its
  bands), `EMA` (plot `EMA`), `Pivots` (plots `PP`, `R1`–`R3`, `S1`–`S3`), a prior-day OHLC indicator (plots
  `Prior Open`, `Prior High`, `Prior Low`, `Prior Close`), an opening-range indicator (`OR High`, `OR Low`).
- Plans already use moving levels: `{ "drawing": tag, "edge": … }` (PLANS.md §2.2). Alerts can reuse the idea.
- Fibonacci retracements and extensions are drawings (D-034 tool kinds). Reading their **level prices** (38.2 %,
  50 %, 61.8 %, …) is new: *inferred* from the drawing's price-level list, needs a probe (§6).

## 3. Proposal

A new optional field on `create_price_alert`: **`levelFrom`**, used instead of a fixed `level`.

| levelFrom | Example | Level at each check |
|---|---|---|
| indicator plot | `{ "chartId": "c2", "indicator": "VWAP", "plot": "PlotVWAP" }` | that plot's value |
| drawing | `{ "chartId": "c2", "drawing": "AB_Z_0007", "edge": "bottom" }` | the drawing's price (as in plans) |
| fib level | `{ "chartId": "c2", "drawing": "<tag>", "fibLevel": 61.8 }` | the price of that fib level |

- **Finding the indicator:** by name and plot, not by position (`i4` can shift). If two indicators have the same name
  (two EMAs), the agent adds `"params": { "Period": 21 }` to pick one; if it is still ambiguous, the create is refused
  with the list of matches.
- **When the level is read (owner, Q2): as soon as it changes.** The AddOn reads the watched plots on the chart's
  own thread every 250 ms (only plots that have an alert; nothing when there are none) and hands new values to the
  alert book. Measured (PROBES §P12): median 0.4 ms per read, no measurable CPU; no helper change needed. Drawings and fib levels are re-read when the drawing changes.
  Pivots and prior-day levels roll over by themselves at the new session. If the source indicator itself only
  calculates on bar close, its line does not move inside the bar, on the chart or in the alert: the alert always
  matches what the chart shows.
- **When it fires:** exactly as today: `on: "tick"` compares every trade with the latest level; `on: "barClose"`
  compares each closed bar. `crossAbove`, `crossBelow`, `cross` unchanged. A moving level that moves through the price
  counts as "price reached it". It fires once; `sound`, `popup` (D-045), `message`, expiry unchanged.
- **If the level disappears** (chart closed, indicator removed, drawing deleted): the alert stays active but
  `watching: false` (amber in the Alerts tab, with the reason) until it comes back or expires.
- **What the agent and the window show:** `level` is the latest value (so existing readers keep working), plus
  `levelFrom` and `levelAt` (when it was read). Alerts tab: "MNQ crosses above VWAP (now 30480.25)".

**Example:** the trader says "alert me with a pop-up when price reaches the VWAP". The agent calls `get_chart`, finds
`VWAP` / `PlotVWAP`, then `create_price_alert { instrument, condition: "cross", levelFrom: { chartId, indicator:
"VWAP", plot: "PlotVWAP" }, popup: true }`.

## 4. Safety

Read-only, like today's alerts: it reads values that `get_indicator_values` already reads and never places, changes or
cancels an order (D-001). No vendor code is copied or bundled (Rule 4): the bridge only reads plot values of whatever
indicator is on the trader's chart at run time.

## 5. Limits (said plainly)

- Every trade is compared with the latest level (a number comparison, as today). A price that jumps past the level
  still fires (the side changed). The delay is the time to pass one value between threads: *inferred* milliseconds,
  measured in the probe.
- A line moves inside the bar only if its indicator does: on the owner's chart VWAP, pivots and the prior-day levels
  run "On bar close" and EMA "On each tick" (PROBES §P12). To make VWAP (and its alert) follow the price inside the
  bar, the trader sets that indicator's Calculate to "On price change". The bridge never changes it on its own.
- A level is at most ~250 ms old when a trade is compared with it.
- The chart must stay open with the helper. A closed chart means the alert is not watching.

## 6. Work (sizes are rough)

| Task | What | Where |
|---|---|---|
| Probe (read-only) | read a fib drawing's level prices; helper on price change: plot values inside the bar, CPU and delay on a busy chart | PC |
| Core | `levelFrom` in `AlertSpec`, the book keeps the latest level and `levelAt`, vectors and tests | cloud or PC |
| MCP + fake | tool schema and description, fake bridge, contract test | cloud or PC |
| AddOn | resolve the level at each bar close, watching/reason, Alerts tab text | PC, owner F5 |
| Walk-through | a VWAP alert, a pivot alert, a fib alert, each with a pop-up, on Sim | PC, owner |

About the size of the price alerts work (D-035) plus the pop-up (D-045).

## 7. Questions for the owner

1. **Scope:** indicator plots + drawings + fib levels all in the first version. **Owner: yes.**
2. **Level timing:** **Owner: on every price change**, not once per bar: "a trader needs to know when a price is
   reached as soon as it happens"; without lag or a performance cost. See §3 and §5.
3. **Missing level:** **Owner: stay active and "not watching" until it comes back or expires.**
4. **Several at once:** **Owner: two separate alerts.**
