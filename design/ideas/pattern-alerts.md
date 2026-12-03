# Pattern alerts (D-047 proposal, 2026-09-29)

Status: **DECIDED (D-047, 2026-09-29): the defaults of §6.** Tasks T-129–T-133. Builds on D-046 (alerts that follow a line)
and the plan expression language (PLANS.md §3, §6).

## 1. What the owner wants

Alerts on conditions that take **several candles**, e.g. "price moves against the trend line, **fails to break it**,
then **continues the trend**", or "a 5-minute candle closes above VWAP". D-046 covers one candle against one line;
this covers sequences and setups. Alerts only notify (sound, Alerts log, pop-up): **never an order** (D-001).

The owner's trend line comes from a **third-party indicator** (not the owner's code). The bridge and any adapter only
read its plot values at run time; its code is never copied, bundled or depended on (Rule 4), and this repo does not
name it.

## 2. Idea: an alert whose trigger is a plan condition

A **condition alert** has a host chart (its period is the trigger series, as for plans) and a `when`: a plan
`Condition` (PLANS.md §3.1). At every closed bar of the host chart the bridge evaluates it on that bar, exactly as the
plan engine does (same core `Evaluator`, dry, no order path at all). When it is true the alert fires.

```json
{ "instrument": "MNQ 12-26", "hostChartId": "c2",
  "when": { "all": [ { "close": "above", "level": { "indicator": "VWAP", "plot": "PlotVWAP" } },
                     { "time": { "from": "09:30", "to": "11:30" } } ] },
  "message": "5m close above VWAP in the morning", "popup": true }
```

## 3. What the language needs (generic pieces, no setup logic)

| Piece | Form | Why |
|---|---|---|
| Indicator level | `PriceExpr` `{ "indicator", "plot", "params"? }` (the D-046 `levelFrom` shape, on the host chart) | Plans read lines only through drawings or adapters today; alerts need VWAP/EMA/pivots/the trend line directly. Plans could use it too. |
| Rejection | `{ "reject": "from_above" \| "from_below", "level": PriceExpr }` | The bar **touched** the level and **closed back** on the side it came from ("fails to break it"). Generic price action. |
| Sequence | `{ "sequence": [Condition, Condition], "within": 1–20 }` | Step 1 true on some bar, then step 2 true within N bars after it ("then continues"). Step 2 can refer to the step-1 bar: `PriceExpr` `{ "stepBar": "high" \| "low" \| "close" }` (e.g. "close above the rejection bar's high"). |

**The owner's example in these pieces** (uptrend; the trend line's plot name is read from `get_chart`):

```json
{ "sequence": [
    { "reject": "from_above", "level": { "indicator": "<trend indicator>", "plot": "<plot>" } },
    { "close": "above", "level": { "stepBar": "high" } } ],
  "within": 3 }
```
"Price came down to the trend line, touched it and closed back above it; within 3 bars a candle closed above that
bar's high."

Anything more specific (how the trend is judged, what counts as a real break, filters) is an **adapter item** in the
owner's own code (PLANS.md §6, T-082): `{ "adapter": "owner.failed_break", "params": { … } }`. The adapter reads the
trend line through `IIndicatorView` by name, as drawn on the chart.

## 4. Behaviour (defaults, see §6)

- Fires **once** by default, like price alerts; expiry as today (next 16:00 New York cutoff, at most 7 days).
- A missing line, chart or adapter error does **not** fire and does not end the alert: it shows "not watching" with
  the reason (D-046 style), and the Activity log gets one WARN line.
- The Alerts tab shows the condition in words (as the plan card does), plus the last evaluation ("bar 10:35: step 1
  true, waiting up to 3 bars").
- `list_alerts` returns `when` and the last evaluation; the event `alert.triggered` carries the bar time.

## 5. Work (rough)

| Task | What | Where |
|---|---|---|
| Core | `indicator` PriceExpr, `reject`, `sequence` + `stepBar`, their checks and vectors; `ConditionAlert` in the book | cloud or PC |
| MCP + fake | `create_condition_alert` (or `when` on `create_price_alert`), descriptions with examples | cloud or PC |
| AddOn | evaluate on bar close via the plan context (bars + indicators on the host chart), window text | PC, owner F5 |
| Owner | optional adapter items for setup-specific rules (T-082, own repo) | owner |
| Walk-through | "5m close above VWAP", a rejection of EMA, the failed-break sequence, on Sim | PC, owner |

## 6. Questions for the owner

1. **Once or every time?** Fire once (default), or re-arm and fire each time the pattern happens until expiry?
2. **Generic pieces** (`reject`, `sequence` + `stepBar`, indicator levels): build them, or do everything through your
   own adapter? *Default: build the generic pieces; adapters for the rest.*
3. **Tool shape:** one tool `create_price_alert` with `when`, or a separate `create_condition_alert`? *Default:
   separate (simpler descriptions for the agent).*
4. **Plans too:** let plans use the new `indicator` level and `reject`/`sequence` as well? *Default: yes, same
   language, one evaluator.*
