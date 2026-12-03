# Idea: a condition that compares two lines (`line … below / above …`)

Status: **decided and built** as D-055 / T-136 (2026-09-30, owner: "go ahead, build D-055 with the defaults": state, and
alerts later). It changes when
plans fire, so where orders go: the owner decides first (KICKOFF-RESUME rules). Read-only for the agent: it drafts, the
owner arms (D-001).

## The question

The owner (2026-09-30, after p_0033 filled on Sim): "if the price closes below the trend **and the trend changes to
bearish**, start a short". p_0033 could only say the first part: a 30-second close below both band plots. It fired while
the band's own lines were still in bullish order (its upper plot above its lower plot); they crossed two bars later. The
plan language compares a **close** with a line; it cannot compare **one line with another**.

## Proposal

One new condition leaf, next to `close` and `touch`:

```json
{ "line": { "indicator": "<name>", "plot": "<plot A>" }, "below": { "indicator": "<name>", "plot": "<plot B>" } }
{ "line": { "indicator": "EMA", "plot": "EMA", "params": { "Period": 8 } }, "above": { "indicator": "VWAP", "plot": "PlotVWAP" } }
```

- True on a closed bar when line A's value is strictly below (or above) line B's value on that bar.
- Either side may be any level the language already reads (indicator plot, drawing, adapter, a fixed price). Two fixed
  prices are refused (always true or always false).
- An unreadable line → `LEVEL_MISSING`, the plan is cancelled, as today.
- It combines with `all` / `any` / `not`. The owner's short becomes:
  `all: [ close below Trigger, close below Average, line Trigger below Average ]`.
- It also works in `after` conditions of management rules and in `extreme_of_run` (e.g. "the run while the band was
  bullish" for a stop at the top of the uptrend, instead of a fixed price).

## Where it is built

Core (parser, evaluator, shared vectors, tests), the MCP schema and tool description, the fake bridge, the AddOn level
reader (already reads plots; it would read two per leaf). No new route. `check_plan` shows both values in its note
("Band.Upper 20000.25 below Band.Lower 20000.50" style, placeholder numbers).

## Questions for the owner (defaults in brackets)

1. State or cross? "Line A is below line B on this bar" (state), or "line A **just** crossed below line B on this bar"
   (cross: below now, not below one bar earlier). [state: a plan armed while already bearish can still fire on the
   first close below the band; add `crossed` later if wanted]
2. Also for alerts ("alert me when the band turns bearish")? [yes, same leaf, later task]
