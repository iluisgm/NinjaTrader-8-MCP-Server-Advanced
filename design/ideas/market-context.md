# Idea: market context for the agent (`get_market_context`)

Status: **proposal, nothing built** (2026-09-30, owner: "write up market context"). Needs the owner's go (DECISIONS
D-053 candidate). Read-only: it never touches orders (D-001) or credentials (D-007).

## The question

The owner (2026-09-30): the agent should see the whole day, and on the 30-second chart that means one or two days of data.
It should find support and resistance and know what the day looks like. "Last 12 bars" cannot do that.

Two things were mixed up. The 12 bars were only a plan's stop rule (fixed by D-052). The agent's view is `get_bars`: up to
2000 bars per call, with paging (`before`). The limit is **cost**, measured on the real bridge on 2026-09-29:

| What | Bars | ≈ Tokens |
|---|---|---|
| `get_bars` 2000 bars (any timeframe) | 2000 | ~44k |
| Two days of 30-second bars | ~5500 | ~120k: most of the context, on every look |
| Today on 5-minute bars | ~200 | ~5k |
| The proposed brief | — | ≤ 3k (hard cap) |

Raw bars also read badly: a model finds levels in 5,500 rows of numbers far worse than code does.

## What works today (no build)

A recipe the agent can follow now, for a morning read:

1. **Structure:** today plus the prior session on 5-minute bars (`get_bars`, ~300 bars, ~7k tokens).
2. **Recent action:** the last 2–3 hours on 1-minute bars (~150 bars).
3. **Entry detail:** only the last 30–60 minutes on 30-second bars (60–120 bars).
4. **Levels already on the chart:** one `get_indicator_values` call for the owner's level indicators (prior day, pivots,
   VWAP bands, opening range), last closed bar.
5. **The picture:** `screenshot_chart` of the 5-minute and 30-second charts.

That costs about 15k tokens per full read. It works, but the agent redoes the same arithmetic every time.

## Proposal: one read-only tool, `get_market_context`

`get_market_context { chartId | instrument, lookbackDays = 3, openingRangeMinutes = 15 }` returns a compact brief,
computed in NinjaTrader. Example shape (placeholder prices, Rule 1):

```json
{ "instrument": "MNQ 12-26", "asOf": "<time>", "session": "RTH", "sessionOpen": "<time>",
  "last": 20000.00,
  "levels": [
    { "id": "prior_high",   "price": 20120.25, "source": "prior RTH session", "setAt": "<time>" },
    { "id": "overnight_low","price": 19980.50, "source": "overnight session", "setAt": "<time>" },
    { "id": "or_high",      "price": 20040.00, "source": "opening range 15 min", "setAt": "<time>" },
    { "id": "vwap",         "price": 20010.75, "source": "session VWAP", "band": 0 }
  ],
  "zones": [
    { "top": 20060.00, "bottom": 20052.25, "kind": "resistance", "touches": 4, "lastTouch": "<time>", "timeframe": "5 Minute" }
  ],
  "today": { "open": 20001.00, "high": 20070.00, "low": 19990.25, "rangeVsAvg": 0.8, "vsVwap": "above", "vsOpeningRange": "inside" },
  "timeframes": [
    { "period": "5 Minute", "trend": "up", "lastSwingHigh": 20070.00, "lastSwingLow": 20020.50, "atr": 12.5 },
    { "period": "30 Second", "trend": "down", "lastSwingHigh": 20008.00, "lastSwingLow": 19998.25, "atr": 2.25 }
  ],
  "yourChart": [ { "indicator": "<name from get_chart>", "plot": "<plot>", "value": 20015.00 } ] }
```

### Where it is computed

- **Core, a pure function over bar arrays** (daily, 5-minute, 1-minute, the host chart's bars) plus session boundaries.
  Tested with shared vectors like the plan engine. No NinjaTrader types.
- **AddOn:** a new route `GET /v1/context` fetches the bars with BarsRequest (`features.barsRequest` is already true),
  calls core, returns JSON. **The route must be added to the approved list in `core/src/Http/Routes.cs`** or the bridge
  refuses to start (SESSIONS x, finding 1).
- **MCP:** tool `get_market_context`, read-only, with an output schema, the fake bridge and a contract test.

### Sessions: exchange time, not display time

The chart's display zone here is not New York, and it has no daylight saving time. Session boundaries (RTH open and close,
overnight start) must come from the **instrument's trading hours in NinjaTrader**. A fixed offset drifts by an hour in
November, a trap the plan vectors already cover (`s14-november-*`). *Inferred:* NinjaTrader exposes the trading hours
template and a session iterator to AddOns. **Probe first** (signatures by reflection, behaviour on Sim) before relying
on it.

### Levels and zones: each one says where it came from

- **Standard levels, computed from bars:** prior RTH open/high/low/close, overnight high/low, today's open/high/low,
  opening range (first N minutes of RTH), initial balance (first hour), session VWAP with 1σ and 2σ bands.
- **Zones (support/resistance), a heuristic:** swing highs and lows on 5-minute bars over `lookbackDays` (a swing =
  higher/lower than k bars on each side), grouped when they sit within a fraction of the 5-minute ATR. Each zone carries
  its **touch count** and **last touch**, so the agent (and the owner) can judge it. Ranked by touches and recency; at
  most ~8.
- **Draw them:** the agent can put the zones on the chart with the existing `draw_zone` tool, so the owner sees exactly
  what the agent sees. Agent drawings are tagged as the agent's and removable (`delete_drawings`).

### "Your chart" (the owner's own setup)

An optional section with the last value of the host chart's own indicator lines, read by name at runtime through the
same path as D-051 levels. Nothing of those indicators is bundled, copied or named in this repo (Rule 4). Standard levels
are always computed from bars, so the tool works for any trader, with or without such indicators.

### Hard cap

The brief is capped at ~3k tokens (levels ≤ 12, zones ≤ 8, timeframes ≤ 3). For more, the agent reads bars on purpose.

## Later, not v1 (separate decisions)

- **Context levels as a `PriceExpr`**, e.g. `{ context: "prior_high" }` in a plan or an alert ("long above the overnight
  high"). This touches the plan language (Rule 3), so it gets its own decision.
- **Volume profile** (POC, value area). From 1-minute bars it is only an approximation; tick data is heavy.
- **A morning-brief MCP prompt** that runs the tool, draws the zones and summarises the day in five lines.

## Work if accepted (for BUILD-PLAN)

1. Probe: trading hours and sessions for an AddOn (PROBES entry; signatures + a Sim check).
2. Core `MarketContext` (sessions, levels, VWAP, swings and zones, per-timeframe summary) + vectors (a normal day, a
   November day across the DST change, a holiday-short session, missing overnight data).
3. AddOn route `GET /v1/context` + `Routes.cs` + BarsRequest plumbing.
4. MCP tool, output schema, fake, contract test; TOOLS.md.
5. Acceptance on Sim: the brief's levels match the chart's own level indicators within a tick; zones drawn and checked
   by the owner.

## Questions for the owner (defaults in brackets)

1. Levels: prior RTH OHLC, overnight H/L, today's O/H/L, opening range, initial balance, VWAP ± 1σ/2σ. Add or drop any?
   [all of them]
2. Opening range length? [15 minutes]
3. Lookback for zones? [3 days]
4. Volume profile in v1? [no: approximate from 1-minute bars; later]
5. Draw the zones automatically when the tool runs, or only when asked? [only when asked]
