# Idea: a stop that holds the pullback low (option b)

Status: **accepted 2026-09-30 (D-052)**, built as T-135. The questions below were answered with the defaults: bars after
the run are included; `within` is required.

## Problem

Seen on Sim (SESSIONS xiii, finding 3). A plan "close above the band → long, stop at the pullback low" used
`bar_extreme` with `extreme_of_last: 12`. While the plan waits, that window slides forward. By the trigger bar the
pullback's low had fallen out of the 12 bars and the stop sat tighter than the owner meant. A bigger `n` fails the
other way: it can reach back past the pullback to an older, far lower low.

What the trader means is **the low of the last pullback**, "the lowest low since price went below the band". The window
is defined by the market, not by a bar count.

## Proposal: `BarSelector` form `extreme_of_run`

```json
{ "type": "bar_extreme",
  "bar": { "extreme_of_run": { "close": "below", "level": { "indicator": "<band>", "plot": "<lower plot>" } },
           "within": 120 },
  "extreme": "auto", "offsetTicks": 1 }
```

At trigger time (the same moment every `BarSelector` is read, PLANS.md §3.3):

1. Walk back from the bar **before** the trigger bar (`k = 1 … within`) to the newest bar where the run condition is
   true. That bar is the **run end**.
2. Keep walking back while the condition stays true. The oldest bar of that unbroken stretch is the **run start**.
3. Pick the bar with the lowest low (long) or highest high (short) among **run start … trigger bar**. That covers the
   pullback and the bars that came back up through the line.

The run condition uses the plan language (§3.1: `close`, `touch`, `time`, `all`/`any`/`not`, levels incl. D-051
indicator levels), judged on each older bar the way `sequence` already does (`ctx.ShiftedBy(k)`). `reject`,
`sequence` and adapters are **not** allowed inside (keeps it stateless and cheap). It has its own limits
(depth ≤ 4, leaves ≤ 16; as built, simpler than counting toward the trigger's).

## Safety (fail closed)

| Case | Result |
|---|---|
| No bar within `within` where the condition held | `STOP_UNRESOLVED`: the plan cancels, nothing sent |
| A level in the run condition cannot be read on some bar | `LEVEL_MISSING`: cancels (never "false") |
| The run is longer than `within` (its start not found) | `STOP_UNRESOLVED` (a stop set from half a run would be arbitrary) |
| Stop too close / too far | T9 `minTicks`, `maxTicks` as today; T11/T13 sizing as today |

- `within`: 1–500 (same cap as `extreme_of_last`), **required**, so the walk is bounded.
- It is read once, at the trigger. After the fill the stop is a normal price, managed only by a management plan.
- It never makes a stop looser than the market allows: T9 still refuses a stop on the wrong side of price.

## What the owner sees

- `check_plan` / the card: "stop = lowest low of the run 23:31:00–23:34:00 (7 bars, close below <plot>), bar 23:32:30".
  So the anchor can be checked on the chart before arming.
- The same form works in a management plan's `trail_stop.bar`. Example: "trail under the last pullback below EMA 8".

## Alternatives considered

- **(a) Extreme since arm** (`NotBefore` = the arm bar). Simple, and frozen at arm. But it misses a pullback that began
  before the owner armed, which is the usual case.
- **(c) An adapter** in the owner's own code (`bar_selector` kind, §6). No core change, but every trader writes C#, and
  `check_plan` cannot explain the anchor.
- **Run end only** instead of the whole run. The last bar below the line is often not the lowest one. Rejected.

## Work if accepted (for BUILD-PLAN)

Core: parser (`extreme_of_run`, `within`, allowed leaves), evaluator (walk + trace note), shared vectors (found, none
found, run too long, level missing on an older bar, short side). MCP: zod `BarSelector`, the `draft_plan`
description, the fake. AddOn: none expected (indicator levels already read by `ctx.Shift`, *inferred*: check with the
type-check). Acceptance on Sim: the same 30-second band plan with this stop, the anchor matching the chart.

## Questions for the owner

1. Include the bars after the run (up to the trigger), as proposed? Or only the run itself?
2. Default `within` if the agent omits it, or keep it required? Proposal: required.
