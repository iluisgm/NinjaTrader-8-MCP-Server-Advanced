# Plans: schema, lifecycle, checks

DRAFT — candidate documentation refresh, 2026-10-03. Checked against the C# plan engine and trade routes.
The execution changes are implemented; behavior in NinjaTrader needs the Playback probes in `PENDING-TESTS.md` §4c.
Setup definitions remain the owner's adapter (§6), not generic bridge rules.

---

## 1. Principles

1. **The trader authorizes; C# executes.** The window can arm a plan; `arm_plan` can arm one exact revision
   on the trader's explicit instruction. `enter_position` creates an already-armed entry plan (§10).
2. **Every check is deterministic C# in the plan engine.** The prompt carries no safety.
3. **Fail closed.** Any doubt at trigger time (missing data, adapter error, unsettled position, stale price) cancels
   the plan with a reason. A cancelled plan never enters.
4. **The engine only touches orders it created** (named `AB:<planId>:…`), **except** a management plan the trader armed
   for an existing position, which may move or resize that position's stop orders (D-026). The card lists them before Arm.
5. **One behavior on every account (D-063).** Account kind is information only. The code has no live gate;
   the trader chooses where to test. Ceiling, switches, outcome reconciliation and an enabled daily-loss guard still apply.
6. **Silent by default** (D-006). Status lives on the plan card. Alerts only on failure (§4.3).

## 2. Schema

### 2.1 `PlanDraft`: what the agent sends

Schema id `nt8bridge.plan/1`. Strict: unknown fields are rejected. Times are `Time` (API.md §3).

| Field | Type | Required | Rules |
|---|---|---|---|
| `name` | string ≤ 60 | yes | Shown on the card. |
| `notes` | string ≤ 500 | no | The user's words, for the card. |
| `account` | string | yes | Must exist. Every account uses the same checks (D-063). |
| `instrument` | string (`FullName`) | yes | Must equal the host chart's instrument. |
| `hostChartId` | string | yes | The chart whose helper evaluates the plan. Its period is the **trigger series** (D-008: timeframe per plan). Its bars and indicators are what the adapter reads ("the number on the screen"). If this chart is closed or reloads while armed, the plan cancels (D-016). |
| `intent` | `"entry"` \| `"scale_in"` \| `"scale_out"` | yes | |
| `side` | `"long"` \| `"short"` | yes | Direction of the position the plan builds or trims. |
| `expectedPosition` | `{ "side": "flat" }` \| `{ "side": "long"\|"short", "qty": int ≥ 1 }` | yes | D-004. `entry` → must be `flat`. `scale_in` / `scale_out` → `side` equals the plan's `side`. |
| `trigger` | `{ "condition": Condition }` | yes | §3.1. Evaluated on the host chart's **bar close** only. |
| `entry` | `{ "type": "market" }` | for `entry`, `scale_in` | Market only for now. |
| `stop` | `StopRule` | for `entry`, `scale_in`; **not allowed** for `scale_out` | §3.4. |
| `sizing` | `{ "mode": "risk", "riskUsd": number > 0, "sizer"?: "<adapter>.<item>" }` \| `{ "mode": "fixed", "qty": int ≥ 1 }` | for `entry`, `scale_in` | D-003: `entry` must use `risk`. `scale_in` may use `fixed` ("add one"). D-065: only a bridge-built `enter_position` plan may use `fixed` entry sizing and omit `maxRiskUsd` (`StaticChecks.S6`). An agent-drafted entry keeps D-003. |
| `maxRiskUsd` | number > 0 | for `entry`, `scale_in` | Hard cap on the computed risk (T13). With `risk` sizing it must be ≥ `riskUsd`. |
| `maxQty` | int ≥ 1 | yes | Plan ceiling. Effective ceiling = `min(maxQty, config.maxQtyCeiling)` (D-003). |
| `exit` | `{ "qty": int ≥ 1 }` | for `scale_out` only | |
| `parentPlanId` | string | for `scale_out` only | The filled plan whose position and stop this trims (D-018). |
| `manage` | `{ "rules": [Rule, …1–6], "minStopDistance"? }` | `entry` only | **D-056, one approval per trade.** The §9.2 rules plus `scale_in`, each with its `after` (`bars_since_entry` allowed). Arming the entry arms them: when the entry fills the bridge creates the management plan (§9) from them, `armedBy: "trade:<entry>"`, and it runs by itself. With `manage`, `maxQty` caps the whole position and `sizing.maxQty` (risk mode) caps the entry order. |
| `expiresAt` | Time | no | Default: the start of the next no-trade window (16:00 New York time, D-021/D-025). If given: in the future, and not later than that default (A3). |

### 2.2 `Plan`: what the bridge stores and returns

`PlanDraft` plus:

| Field | Type | Set by |
|---|---|---|
| `planId` | `"p_0001"` (counter, never reused) | bridge |
| `revision` | int, starts at 1, +1 on every draft save | bridge |
| `hash` | first 12 hex of SHA-256 of the canonical JSON of the `PlanDraft` fields (keys sorted, no whitespace) | bridge. Shown on the card. |
| `state` | §4 | engine / window |
| `createdAt`, `updatedAt` | Time | bridge |
| `armedAt`, `armedRevision`, `armedBy` | Time, int, `"window"` or `"agent"` | window click or `arm_plan` on the trader's instruction; `enter_position` also records `"agent"` |
| `stateReason` | code (§5) or null | engine |
| `result` | `{ entryOrderId, stopOrderId, filledQty, avgFillPrice, stopPrice, riskUsd, triggerBarTime }` or null | engine |
| `lastCheck` | `CheckResult` (§5.3) of the last evaluation or dry run | engine |
| `hostChart` | `{ "instrument", "period": Period }` or null (T-139) | bridge, when the draft is saved or replaced; read-only. The chart `hostChartId` named at that moment; null for a plan drafted before host-chart safety (A13 refuses it: redraft) |
| `timing` | `{ draftedAt, armedAt, triggerBarClose, firedAt, entryFilledAt, stopAcceptedAt }`, each a Time or null (T-140) | bridge, read-only. `draftedAt` = `createdAt` (revision 1); `armedAt` = `armedAt`; `triggerBarClose` = close time of the bar that triggered the plan; `firedAt` = the plan-clock time the engine's checks ran at (read when its evaluation of the bar starts: the snapshot reads and checks that follow count in "filled in"; a dry run stamps it too, then ends `DRY_RUN_WOULD_ENTER`); `entryFilledAt` = first fill of the plan's own market order (a `scale_out` plan: its exit); `stopAcceptedAt` = its protective stop first Accepted or Working. Each is set once and the first value stays. Clocks (D-057): `armedAt`, `triggerBarClose` and `firedAt` are on the plan's clock (replay time on a Playback account); `draftedAt` and the two fill stamps are real time, so on a Playback account never subtract across those two groups. The bridge also records which clock (`real` or `replay`) at the arm, in plans.json only. A draft that carries `timing` is refused (`UNKNOWN_FIELD`). |

## 3. Expression language

Small on purpose. Anything setup-specific is an **adapter item** (§6), referenced as `"<adapter>.<item>"`.

### 3.1 `Condition`

Evaluated once per closed bar of the host chart, on that bar ("the trigger bar", `barsAgo = 0`).

| Form | True when |
|---|---|
| `{ "all": [Condition, …] }` | every child is true (1–8 children) |
| `{ "any": [Condition, …] }` | at least one child is true (1–8 children) |
| `{ "not": Condition }` | the child is false |
| `{ "close": "above" \| "below", "level": PriceExpr }` | the trigger bar's close is strictly above / below the level |
| `{ "touch": "at_or_above" \| "at_or_below", "level": PriceExpr }` | the trigger bar's high ≥ level / low ≤ level |
| `{ "time": { "from": "HH:mm", "to": "HH:mm" } }` | the trigger bar's close time (display time zone) is in `[from, to)`; `from` > `to` wraps midnight (e.g. 18:00–09:30, the overnight session); `from` = `to` is invalid |
| `{ "adapter": "<adapter>.<item>", "params": { … } }` | the adapter item (kind `condition`) returns true |
| `{ "bars_since_entry": n }` | **D-056.** At least `n` (1–500) host bars have closed since the entry filled (a trade's management) or since the management plan was armed. Only in a management rule's `after`; elsewhere invalid. |
| `{ "line": PriceExpr, "below" \| "above": PriceExpr }` | **D-055.** Line A's value is strictly below / above line B's value on the trigger bar, compared unrounded (offsets applied). Exactly one of `below` / `above`; two numbers, or A = B, are invalid. A side that cannot be read (or is ≤ 0) → `LEVEL_MISSING`. Plans only (a condition alert refuses it for now). |

Limits: nesting depth ≤ 4, total leaves ≤ 16. An adapter or level **error** is not "false": it cancels the plan (`ADAPTER_ERROR`, `LEVEL_MISSING`).

### 3.2 `PriceExpr`

| Form | Value |
|---|---|
| number | that price |
| `{ "drawing": "<tag>", "edge": "top" \| "bottom" \| "price" }` | the drawing's current price, read at evaluation time (agent or user drawing). A missing drawing → `LEVEL_MISSING`. |
| `{ "adapter": "<adapter>.<item>", "params": { … } }` | adapter item of kind `price` |
| `{ "r": number }` | `scale_out` only: parent entry price ± r × parent initial risk distance (+ for long, − for short) |
| `{ "indicator": "<name>", "plot": "<plot>", "params": { … }? }` | **D-051.** That plot of an indicator on the **host chart** (name and plot as `get_chart` shows them; `params` picks one of several with the same name), read on the bar being judged: the trigger bar, or the bar a management rule runs on. Found like a D-046 `levelFrom` line. Not readable (no such indicator or plot, no value on that bar) → `LEVEL_MISSING`, which cancels the plan. A band (cloud) of two plots: `all` with one `close` per plot. |

Any object form may add `"offsetTicks": int` (−100..100). Every result is rounded to the tick.

### 3.3 `BarSelector`

Picks **one bar of the host chart at trigger time**. This is how a stop can refer to a candle that did not exist at
arm time (D-008, use case 7).

| Form | Picks |
|---|---|
| `{ "trigger_bar": true }` | the bar that just closed |
| `{ "bars_ago": k }` | k bars before the trigger bar (0–500) |
| `{ "extreme_of_last": n }` | among the last n bars including the trigger bar (1–500): the one with the highest high (short) or the lowest low (long) |
| `{ "adapter": "<adapter>.<item>", "params": { … } }` | adapter item of kind `bar_selector`. It returns `barsAgo`, or null for none (→ `STOP_UNRESOLVED`). |
| `{ "extreme_of_run": Condition, "within": w }` | **D-052.** The last pullback. Walk back from the bar before the trigger bar (1..w, w 1–500, required) to the newest bar where the condition is true (the run end), then on while it stays true (the run start). Among run start … trigger bar: the lowest low (long) or highest high (short); ties, the newest. No such bar in the window, or a run whose start is not inside it (or not loaded) → `STOP_UNRESOLVED`; a level that cannot be read on an older bar → `LEVEL_MISSING`. The condition is §3.1 without adapters (and without reject/sequence), judged on each older bar like `sequence` step 1, with its own limits (depth ≤ 4, leaves ≤ 16). The check line (T8) names the run and the bar. |

### 3.4 `StopRule`

| Form | Stop price |
|---|---|
| `{ "type": "price", "price": PriceExpr }` | that price |
| `{ "type": "bar_extreme", "bar": BarSelector, "extreme": "auto" \| "high" \| "low", "offsetTicks": int = 1 }` | the selected bar's high or low. `auto` = high for short, low for long. `offsetTicks` moves the stop **away from price** (short: up, long: down). |
| `{ "type": "same_as_position_stop" }` | `scale_in` only. The single price of the working protective stops of the current position (API.md §5.3 rule). No stop → `STOP_MISSING`. Stops at two different prices → `STOP_AMBIGUOUS`. |

Optional on any stop rule: `"minTicks": int` (default `config.minStopDistanceTicks`), `"maxTicks": int` (no default).

### 3.5 Sizing (D-003)

- `entryRef` = last traded price when the trigger passes (market entry).
- `distancePts = |entryRef − stopPrice|`.
- `risk` mode: `qty = floor(riskUsd ÷ (distancePts × pointValue))`. If `sizer` is set, the adapter's sizer returns the qty
  instead (the trader's own risk tool) and every check below still applies.
- `fixed` mode: `qty = sizing.qty`.
- Then the **ceiling caps** the qty: `qty = min(qty, effective ceiling)`. Fewer contracts means less risk than the max,
  which is fine (D-017). The CheckResult records `cappedFrom` when this happens.
- If `qty < 1` (even one contract risks more than `riskUsd`) → cancel `SETUP_OVERSIZED` (T11).
- Then T13 checks the final risk.

## 4. Lifecycle

### 4.1 States

`draft` → `armed` → `triggered` → `filled`, plus `held` (armed but paused after a data drop, D-023) and the end states
`cancelled`, `expired`, `disarmed`, `failed`.

| From | Event | To | Who | Alert? |
|---|---|---|---|---|
| — | `draft_plan` (create) | `draft` | agent (API) | no |
| `draft` | `draft_plan` (replace) | `draft` (revision +1) | agent | no |
| `draft` | `discard_draft` or window **Delete** | *(removed)* | agent / trader | no |
| `draft` | window **Arm**, A1–A7 pass | `armed` | **trader only** | no |
| `armed` | window **Disarm** | `disarmed` | trader | no |
| `armed` or `held` | `disarm_plan` when the trader asks in chat (D-040, one call) | `disarmed` `DISARMED_BY_AGENT` | agent, at the trader's request | no |
| `armed` | now ≥ `expiresAt`, or the no-trade window starts (16:00, D-021) | `expired` | engine (1 s timer and every bar close) | no (not a failure) |
| `armed` | the condition is true and T2–T14 pass | `triggered` (entry sent) | engine | no |
| `armed` | the condition is true and any of T2–T14 fails | `cancelled` + reason | engine | **yes** |
| `armed` | adapter error, missing level | `cancelled` + reason | engine | **yes** |
| `armed` | host chart closed, or its instrument/period changed (D-016) | `cancelled` `HOST_CHART_LOST` | engine | **yes** |
| `armed` | data connection drops, or the host chart reloads with the same chartId, instrument and period (D-023) | `held` `DATA_DROPPED` / `CHART_RELOADED` | engine | **yes** |
| `held` | window **Continue** (connection back; A1–A7 re-run) | `armed` | trader's Continue or `arm_plan` on the held plan on his instruction; same checks | no |
| `held` | window **Disarm**, or confirmed agent disarm (D-019) | `disarmed` | trader / agent with confirmation | no |
| `held` | expiry or the 16:00 cutoff | `expired` | engine | no |
| `held` | host chart closed or its period changed | `cancelled` `HOST_CHART_LOST` | engine | **yes** |
| `armed` | NinjaTrader / bridge restart | `disarmed` `BRIDGE_RESTARTED` (on load) | engine | **yes** (once, listing them) |
| `triggered` | entry filled and stop confirmed (F1–F3) | `filled` | engine | no |
| `triggered` | entry rejected | `failed` `ENTRY_REJECTED` | engine | **yes** |
| `triggered` | stop rejected / not placeable → plan qty flattened | `failed` `STOP_REJECTED` / `STOP_UNPLACEABLE` | engine | **yes** |
| `triggered` | restart while triggered | `failed` `INTERRUPTED` ("check your position") | engine | **yes** |

Rules:
- Reasons not named in the table (T-072): window Disarm → `DISARMED_IN_WINDOW`; window Reject on a draft (D-056) → `cancelled REJECTED_IN_WINDOW` (no alert, archived like any ended plan; `reject_draft` → `cancelled REJECTED_BY_AGENT`, same rules; `flatten_account` disarms the account's armed and held plans → `disarmed DISARMED_BY_FLATTEN`); expiry → `EXPIRED` (its time) or
  `SESSION_CUTOFF` (the no-trade window started first). Arm/Continue refusals shown on the card: `PLAN_NOT_EDITABLE` /
  `PLAN_NOT_HELD` (A1 state), `STATIC_ISSUES` (A1), `REVISION_MISMATCH` (A2), `NO_TRADE_WINDOW`, `EXPIRY_TOO_SOON`,
  `EXPIRY_OUT_OF_SESSION` (A3), `TOO_MANY_ARMED` (A7, counted in the core with held plans), or the code of the live check
  that failed (A4–A6, from the AddOn). A held plan that is disarmed on restart also gets `BRIDGE_RESTARTED`.
- `armed` and later states are **immutable**. The agent can only read them.
- The Arm button carries the card's `revision` and `hash`. If the plan changed after the card was drawn → no arm, and
  the card redraws (`REVISION_MISMATCH`).
- **Data drop (D-023).** A drop of the data connection while armed moves the plan to `held`: it never triggers while
  held. The card turns amber: "Data dropped at hh:mm:ss — continue with this plan?" [Continue] [Disarm], and one alert
  fires. Continue is enabled only when the connection is back. It re-runs A1–A7 and the plan returns to `armed`. Only
  bars that close after Continue can trigger it (§4.2). The agent sees `held` and may resume through `arm_plan` only on the trader's instruction.
- A reload of the host chart caused by the reconnect (same chartId, instrument and period, helper back within 60 s)
  re-attaches the plan in `held`. It is not cancelled. The chartId surviving a reload is probe T-031.
- `filled` ends the plan. v1 does not manage the trade afterwards (no trailing, no break-even).
- **Dry mode** (`engineMode: "dry"`, the default until BUILD-PLAN T-079): when T2–T14 pass, nothing is sent and the plan
  goes to `cancelled` with reason `DRY_RUN_WOULD_ENTER`, with the would-be entry, stop and qty in `lastCheck`. No alert.

### 4.2 When the engine evaluates

- On the host chart helper's `OnBarUpdate` for a **closed** bar (`Calculate.OnBarClose`, or `IsFirstTickOfBar` for the
  previous bar, *inferred*), handed to the engine off the chart thread.
- **Live bars only:** the bar's close time must be within `max(3 s, 10 % of the bar period)` of the real clock.
  Otherwise it is skipped as stale and logged. This also stops historical, replay and reconnect fill-in bars from
  triggering (DESIGN §6: key guards on real time, not bar time).
- Only bars whose close time is after `armedAt` (and after the last Continue, if the plan was `held`).
- One plan evaluates at a time per account + instrument (engine lock, T4).

### 4.3 Alerts (D-006)

Alert = one NinjaTrader Alerts-window entry (*inferred* API; probe T-077) + an amber line on the plan card + an ERROR
log line. No sound or pop-up unless the owner asks. Alerts fire only on the rows marked **yes** above. Silent otherwise.

## 5. Checks

### 5.1 When a draft is saved: static issues (`S`)

These are returned as `issues[]`. `error` blocks arming, `warning` does not. Each issue is
`{ "severity", "code", "path", "message" }`. `path` names the field: dot-separated keys and `[i]` for array items, root fields
bare, e.g. `trigger.condition.all[1].level.offsetTicks`, `stop.bar.bars_ago`, `expectedPosition.qty`; an unknown field's path
includes its own key. The TypeScript schema (T-071) reports the same paths for S1 and S6.

**Codes (T-070):** S1 → `UNKNOWN_FIELD`, `MISSING_FIELD`, `WRONG_TYPE`, `BAD_VALUE` (enum, length, range, format, not exactly one
form), `CONDITION_TOO_DEEP` (at the first node deeper than 4), `CONDITION_TOO_LARGE` (at `trigger.condition`, > 16 leaves) ·
S6 `INTENT_FIELDS` · S7 `EXPIRY_PAST` · S9 `POSITION_INTENT` · S12 `MAX_RISK_BELOW_RISK` · S14 `EXPIRY_OUT_OF_SESSION` ·
S2 `INSTRUMENT_UNKNOWN` · S3 `ACCOUNT_UNKNOWN` · S4 `HOST_CHART` · S5 `ADAPTER_ITEM` · S8
`DRAWING_UNKNOWN` · S11 `QTY_ABOVE_CEILING` (warning) · S13 `PARENT_PLAN` (T-076, core `LiveChecks`). An S1 failure means no draft can be built (the bridge answers `400 INVALID_ARGUMENT` with the issues);
S6 and later are returned with the saved draft. Ranges not stated elsewhere: `bar_extreme.offsetTicks` 0..100 (away from
price only), `minTicks` 0..1000, `maxTicks` 1..10000 and ≥ `minTicks`, `r` in (0, 20], price numbers > 0, `hostChartId` like
`c1`, `parentPlanId` like `p_0004`, adapter refs `[a-z0-9_]+.[a-z0-9_]+`, adapter params are numbers, strings or booleans.

| Id | Check | Severity |
|---|---|---|
| S1 | Schema valid (§2.1), limits (§3.1) | error |
| S2 | Instrument exists | error |
| S3 | Account exists | error |
| S4 | Host chart exists, helper `ready`, same instrument | error |
| S5 | Every adapter item exists, has the right kind, and its params validate | error |
| S6 | Intent combinations (§2.1); only bridge-built entry plans waive risk sizing and required `maxRiskUsd` (`StaticChecks.S6`, D-065) | error |
| S7 | `expiresAt` in the future | error |
| S8 | Every `drawing` tag exists | error |
| S9 | `expectedPosition` consistent with `intent` and `side` | error |
| S14 | `expiresAt` not inside the no-trade window and not after the next one starts (D-021). Exactly at the cutoff (16:00) is allowed: it is the default. | error `EXPIRY_OUT_OF_SESSION` |
| S11 | `maxQty` > `config.maxQtyCeiling` → the effective ceiling is lower | warning |
| S12 | `maxRiskUsd` < `riskUsd` | error |
| S13 | `scale_out`: parent plan exists, is `filled`, same account and instrument | error |

### 5.2 Arm time (`A`, window click) and trigger time (`T`, engine)

**Arm (all must pass, otherwise the Arm button shows the failing reason and nothing changes):**
A1 state is `draft` and S1–S14 re-run now with no errors · A2 revision and hash match the card · A3 now is **not** in the
no-trade window, and `expiresAt` > now + 1 min and ≤ the start of the next no-trade window (D-021) · A4 account connected ·
A6 host chart helper `ready` and receiving
live data · A7 ≤ 10 armed plans on this account.

**A13 (T-139): a plan keeps the chart it was written for.**
- **When it runs:** **last**, after A1–A12, at the window's Arm, the pop-up's Approve (the same Arm), Continue after
  `held` (D-023), when the management plan of a trade starts at the entry's fill (D-056 A), and as a line of
  `check_plan`.
- **The rule:** the chart that `hostChartId` names **now** must be open, have its helper ready, and show the instrument
  and period recorded for the plan. The instrument is compared as `FullName` text and the period by type and value,
  never by object reference.
- **`HOST_CHART_CHANGED`:** the chart does not match. The reason names both charts, e.g. `written for MNQ 12-26 · 1
  Minute; c5 is now MNQ 12-26 · 2 Minute: redraft`. A closed chart, a chart with no ready helper, and a bar type the API
  cannot name are refused in the same words.
- **`HOST_CHART_UNKNOWN`:** the plan has no recorded chart (drafted before this check, or saved while its chart could not
  be read). Redraft it.
- **Where the record comes from:** the bridge records the chart when the draft is saved or replaced (`POST` / `PUT
  /v1/plans`), from its own chart registry, as `hostChart { instrument, period }`. It is kept with the plan, outside the
  draft and its hash. The agent cannot send it: a draft that carries `hostChart` is refused as an unknown field (S1).
- **Plans with a parent** (`parentPlanId`: a management plan of a filled plan, a scale-out, and the management plan the
  bridge creates at the entry's fill):
  - on the **same chart id** as the parent, the plan keeps the parent's recorded chart, so a chart that changed since
    the parent was written is not read again;
  - on another chart id, it takes that chart's own reading.

  A standalone `manage` plan (`position`) records its own.
- **What it can do:** A13 only adds refusals (it runs only when every other arm check passed) and places no order.
- **While a plan is armed (D-016, wired 2026-10-02):** before each bar is judged, and again just before any order (or a
  dry run's "would send"), the same comparison runs. A plan whose chart is no longer the one it was written for ends
  `cancelled HOST_CHART_LOST` with an alert, and nothing is sent. A management plan does the same before it acts.
- **Parents and restarts:** only the management plan the bridge makes at the entry's fill inherits the entry's chart.
  Every draft from the agent takes a fresh read, so redrafting fixes a changed chart. A record read back from plans.json
  comes from an earlier load of the bridge (chart ids restart with every load), so A13 answers `HOST_CHART_UNKNOWN`:
  "the bridge restarted since this plan was written: redraft".

**Trigger (in this order; the first failure cancels the plan with that code, and T1 false just waits):**

| Id | Check | Fail code |
|---|---|---|
| T0 | Gate, not a check: plan `armed`, bar live (§4.2), now < `expiresAt` and not in the no-trade window (else → `expired`) | — |
| T1 | Condition true on the trigger bar | *(stays armed)* |
| T2 | Account and data connection are `Connected` | `NOT_CONNECTED` |
| T4 | No other plan of this account + instrument is `triggered` | `BUSY` |
| T5 | Position settled: no execution on account + instrument in the last 1000 ms. If there was one, wait up to 2000 ms for 1000 ms of quiet. | `POSITION_UNSETTLED` |
| T6 | Position matches `expectedPosition` (instrument compared by `FullName`) | `POSITION_MISMATCH` |
| T7 | `entry`: **no** working orders at all on account + instrument (stray stops from an earlier trade would sit next to the new position). `scale_in`: the only working orders are protective stops. | `WORKING_ORDERS_PRESENT` |
| T8 | Stop price resolved and rounded to the tick | `STOP_UNRESOLVED` / `STOP_MISSING` / `STOP_AMBIGUOUS` |
| T9 | **Stop side (D-005):** short → `stop ≥ last + minTicks × tick`; long → `stop ≤ last − minTicks × tick` | `STOP_WRONG_SIDE` (stop on or past price) / `STOP_TOO_CLOSE` |
| T10 | `maxTicks` set → distance ≤ `maxTicks × tick` | `STOP_TOO_FAR` |
| T11 | qty ≥ 1 after sizing (a sizer error counts as failure) | `SETUP_OVERSIZED` / `SIZER_FAILED` |
| T12 | Not a check: qty above the effective ceiling is **reduced** to it (D-017) and `cappedFrom` is recorded | — |
| T13 | `qty × distancePts × pointValue` ≤ `maxRiskUsd` (and ≤ `riskUsd` in risk mode) | `RISK_EXCEEDED` |
| T14 | Last price is ≤ 5 s old and ≤ 5 s ahead of the plan clock (D-057) | `STALE_PRICE` |

`scale_out` runs T0–T6 and T14 (T6 also needs position qty ≥ `exit.qty`), plus T15: the working protective stop of the
position was created by the engine for `parentPlanId` → otherwise `STOP_NOT_OWNED`. This is widened by D-026 through §9. Scale-out and other management is
designed in §9 (D-018).

**After the entry is sent (`triggered`):**

| Id | Rule |
|---|---|
| F1 | On each entry execution, make the plan's stop cover the **cumulative filled qty**. First fill → submit `StopMarket` named `AB:<planId>:S` at the stop price. Later partial fills → `ChangeOrder` the quantity **and re-send the stop's own current `StopPrice`** (DESIGN §6). |
| F2 | Before submitting the stop, re-check the stop side against the last price. Already past → no valid stop is possible → flatten the filled qty with a market order `AB:<planId>:X` → `failed STOP_UNPLACEABLE`. |
| F3 | The stop must reach `Accepted` or `Working` within 3000 ms. `Rejected` or a timeout → flatten the filled qty (`AB:<planId>:X`) → `failed STOP_REJECTED`. |
| F4 | Entry not fully filled within 5000 ms → the engine cancels **its own** entry order's remainder. The stop covers what filled. State `filled` with note `PARTIAL`. |
| F5 | Entry `Rejected` → `failed ENTRY_REJECTED` (no position was opened). |

**Settled in T-074 (core `TriggerChecks`, `FillRules`), all fail-closed:** T0 waits (no action) with `NOT_ARMED`,
`BAR_BEFORE_ARM` or `STALE_BAR`; a condition error cancels with its code (`ADAPTER_ERROR`, `LEVEL_MISSING`) before T1; no last
price at all fails T9 as `STALE_PRICE`; T5 returns a wait until 1000 ms after the last execution, at most 2000 ms after the
trigger. F3 also treats a stop that is `Cancelled` before it works as rejected. F4 with nothing filled after 5000 ms cancels the
entry and ends `failed ENTRY_TIMEOUT` (alert). A fill that arrives after a failure is flattened at once. Scale-out order
handling (§7 D, §9) stays with T-081.

Order names: entry `AB:<planId>:E`, stop `AB:<planId>:S`, flatten `AB:<planId>:X`. This makes `origin: "plan:<planId>"`
exact in API.md §5.3.

**Known risk this does not remove (DESIGN Q1–Q3):** between the entry fill and the stop being accepted, the position is
unprotected, and if NinjaTrader dies in that window it stays unprotected. Owner must verify Q1–Q3 with the broker before
live is ever considered. Sim is unaffected.

### 5.3 `CheckResult` (dry run and last evaluation)

```json
{ "at": "<Time>", "planId": "p_0004", "revision": 2,
  "triggerBarTime": "<Time>",
  "condition": { "value": false, "detail": [ { "path": "all[0]", "value": true }, { "path": "all[1]", "value": false, "note": "close 20101.25 not below 20100.00" } ] },
  "checks": [ { "id": "T6", "passed": true, "detail": "flat = flat" }, { "id": "T9", "passed": true, "detail": "stop 20152.25 ≥ last 20101.25 + 4 ticks" } ],
  "entryRef": 20101.25, "stopPrice": 20152.25, "qty": 1, "riskUsd": 102.00,
  "wouldEnter": false,
  "issues": [] }
```
`check_plan` evaluates the condition on the **last closed bar** and runs T2–T14 as if it had triggered now. It never
changes state and never sends anything. `wouldEnter` = condition true and every check passes.

## 6. Adapters (D-002)

Setup-specific logic plugs in here. Adapters are C# classes in the **owner's own code** (outside this repo), compiled
into NinjaTrader together with the AddOn. This repo ships only the interface and a generic `sample` adapter for Sim tests.

```csharp
// UNCHECKED TEXT — not compiled. Lives in the NinjaTrader-free core (AgentBridge.Core.Plans).
public enum AdapterItemKind { Condition, BarSelector, Price, Sizer }

public sealed class AdapterParam {
    public string Name; public string Type;          // "int" | "double" | "bool" | "string" | "enum"
    public bool Required; public object Default; public double? Min; public double? Max; public string[] Options;
}

public sealed class AdapterItem {
    public string Id;                                  // "hardest_fight_bar" → referenced as "lf.hardest_fight_bar"
    public AdapterItemKind Kind; public string Description; public IList<AdapterParam> Params;
}

public struct AdapterResult<T> {                       // Ok=false is an ERROR (plan cancels), not "false"
    public bool Ok; public T Value; public string Error;
}

public interface IBarView {                            // host chart series; barsAgo 0 = trigger bar
    int Count { get; }
    double Open(int barsAgo); double High(int barsAgo); double Low(int barsAgo); double Close(int barsAgo);
    double Volume(int barsAgo); DateTimeOffset Time(int barsAgo);
}

public interface IIndicatorView {                      // indicators on the host chart, by Name and plot name
    AdapterResult<double?> Value(string indicatorName, string plotName, int barsAgo);
}

public interface IPlanContext {
    string Instrument { get; } double TickSize { get; } double PointValue { get; }
    string Side { get; }                               // "long" | "short"
    IBarView Bars { get; } IIndicatorView Indicators { get; }
    DateTimeOffset Now { get; }
    IDictionary<string, object> State { get; }         // per plan + adapter; kept while armed, cleared on end
}

public interface IPlanAdapter {
    string Name { get; }                               // lowercase [a-z0-9_]+, unique
    string Version { get; }
    IList<AdapterItem> Items { get; }
    AdapterResult<bool>    EvaluateCondition(string itemId, IDictionary<string, object> args, IPlanContext ctx);
    AdapterResult<int?>    SelectBar(string itemId, IDictionary<string, object> args, IPlanContext ctx);
    AdapterResult<double?> ComputePrice(string itemId, IDictionary<string, object> args, IPlanContext ctx);
    AdapterResult<int?>    ComputeQty(string itemId, IDictionary<string, object> args, IPlanContext ctx,
                                      double entryRef, double stopPrice, double riskUsd);
}
```

- **Discovery:** at AddOn start, reflection over loaded assemblies for public, non-abstract types implementing
  `IPlanAdapter` with a public parameterless constructor. If two adapters share a name, **both** are disabled and the
  window shows an amber warning.
- **Budget:** each call should take < 50 ms (a warning is logged above that). An exception or a call taking more than
  500 ms → `AdapterResult` error → plan `cancelled ADAPTER_ERROR` + alert.
- **Why `IIndicatorView` reads by name from the host chart:** the adapter sees the owner's trend cloud exactly as drawn,
  with no second copy that could disagree.
- `GET /v1/adapters` returns `{ name, version, items: [ { id: "<name>.<item>", kind, description, params } ] }`.
- **Evaluation (T-073):** `all`/`any` stop at the first child that decides them (an adapter behind a false time window is not
  called). The sample adapter's SMA is the mean of the last `period` closes ending at that bar; too few bars → error.

**`sample` adapter** (in this repo, generic, for Sim testing only. **Not** the owner's definitions):

| Item | Kind | Meaning |
|---|---|---|
| `sample.close_vs_sma` | condition | params `period` (int, default 20), `side` (`above`/`below`): the trigger bar closes on that side of an SMA computed from the host bars |
| `sample.cross_extreme_bar` | bar_selector | params `period`: since the close last crossed the SMA **against the plan's side** (down for long, up for short: the attack), the bar with the lowest low (long) / highest high (short). No such cross in the loaded bars → no bar (`STOP_UNRESOLVED`). |
| `sample.sma` | price | params `period`: SMA value on the trigger bar |

## 7. The use cases as plans

Adapter names starting `lf.` are **placeholders** for the owner's adapter (deferred definitions). The structure is what
matters here.

**A. Use case 6: "short on a confirmed break of the trend; stop at the high of the last candle inside the trend."**
```json
{ "name": "Short the confirmed 1m trend break", "account": "Sim101", "instrument": "MNQ 12-26",
  "hostChartId": "c2", "intent": "entry", "side": "short", "expectedPosition": { "side": "flat" },
  "trigger": { "condition": { "adapter": "lf.trend_break_confirmed", "params": { "direction": "down" } } },
  "entry": { "type": "market" },
  "stop": { "type": "bar_extreme", "bar": { "adapter": "lf.last_bar_inside_trend", "params": {} }, "extreme": "high", "offsetTicks": 1 },
  "sizing": { "mode": "risk", "riskUsd": 70 }, "maxRiskUsd": 75, "maxQty": 3,
  "expiresAt": "2026-09-26T12:00:00.000-04:00" }
```

**B. Use case 7: stop from a candle that does not exist yet (works long and short: flip `side`).**
```json
{ "name": "Failed attack on the 30s trend: long", "account": "Sim101", "instrument": "MNQ 12-26",
  "hostChartId": "c1", "intent": "entry", "side": "long", "expectedPosition": { "side": "flat" },
  "trigger": { "condition": { "adapter": "lf.failed_attack_entry", "params": {} } },
  "entry": { "type": "market" },
  "stop": { "type": "bar_extreme", "bar": { "adapter": "lf.hardest_fight_bar", "params": {} }, "extreme": "auto", "offsetTicks": 1 },
  "sizing": { "mode": "risk", "riskUsd": 70 }, "maxRiskUsd": 75, "maxQty": 3,
  "expiresAt": "2026-09-26T11:30:00.000-04:00" }
```
At arm time the stop is a *rule*. When `lf.failed_attack_entry` becomes true on a closed 30 s bar, `lf.hardest_fight_bar`
picks the bar (it exists by then), the stop is its low − 1 tick, and T9 checks it against price. The adapter can keep the
state of the attack across bars in `ctx.State`.

**C. Use case 8, scale in: "if it pulls back to the zone and holds, add one with the same stop."**
```json
{ "name": "Add 1 on zone hold", "account": "Sim101", "instrument": "MNQ 12-26", "hostChartId": "c2",
  "intent": "scale_in", "side": "short", "expectedPosition": { "side": "short", "qty": 1 },
  "trigger": { "condition": { "all": [
      { "touch": "at_or_above", "level": { "drawing": "AB_Z_0007", "edge": "bottom" } },
      { "close": "below", "level": { "drawing": "AB_Z_0007", "edge": "bottom" } } ] } },
  "entry": { "type": "market" }, "stop": { "type": "same_as_position_stop" },
  "sizing": { "mode": "fixed", "qty": 1 }, "maxRiskUsd": 120, "maxQty": 1,
  "expiresAt": "2026-09-26T12:00:00.000-04:00" }
```
The added contract gets **its own** stop order at the same price. The existing stop is not touched.

**D. Use case 8, scale out: "take one off at 1R."** (D-018; order handling in §9)
```json
{ "name": "Trim 1 at 1R", "account": "Sim101", "instrument": "MNQ 12-26", "hostChartId": "c2",
  "intent": "scale_out", "side": "short", "parentPlanId": "p_0004",
  "expectedPosition": { "side": "short", "qty": 2 },
  "trigger": { "condition": { "touch": "at_or_below", "level": { "r": 1 } } },
  "exit": { "qty": 1 }, "maxQty": 1, "expiresAt": "2026-09-26T15:00:00.000-04:00" }
```
Order handling: send the market exit `AB:<planId>:E` for `exit.qty`. On fill, `ChangeOrder` the parent's stop quantity
down by the filled qty, re-sending its own `StopPrice` (D-018 allows the engine to change the stops it created). If that
change fails → alert (the position now has a stop larger than itself: `STOP_QTY_EXCEEDS_POSITION`).

## 8. Persistence and restart

- `plans.json` (API.md §8) holds every plan and its history. Plans that ended more than 30 days ago are pruned at start.
- On AddOn start: `armed` → `disarmed BRIDGE_RESTARTED`; `triggered` → `failed INTERRUPTED`. One alert lists them.
  **A restart never re-arms anything.** The arm click belongs to one NinjaTrader session.

## 9. Trade management (D-018, D-026): design v1

Status: **designed 2026-09-29 (T-081); owner's answers recorded (D-048, §9.9). Built 2026-09-29 (D-050): core T-085/T-086,
AddOn T-087 (dry) and T-088 (Sim), dry run by default; the owner's Sim runs and T-089 are next.** Indicator levels are open to plans, `after` included, since D-051; reject and sequence stay condition alerts only.
Nothing here is built. Money rules unchanged: the agent only **drafts**; the trader **arms** in the window (D-001);
every order action is C# in the engine; Sim first, dry mode first.

### 9.1 What a management plan is

A plan with `intent: "manage"` that follows **one open position** (account + instrument) and changes **only its exit
orders** (stops, targets), on bar closes of its host chart, by rules the trader armed. It never opens or adds to a
position. It works for a position a plan opened (`parentPlanId`) or one it did not (`position`, D-026: manual, Chart
Trader, ATM).

| Field | Type | Rules |
|---|---|---|
| `intent` | `"manage"` | |
| `parentPlanId` \| `position` | string \| `{ "account", "instrument" }` | exactly one. With `parentPlanId` the account and instrument come from that `filled` plan. |
| `expectedPosition` | `{ "side": "long"\|"short", "qty": int ≥ 1 }` | the position as the trader sees it when drafting (D-004). Checked at Arm and before every action. |
| `hostChartId` | string | the chart whose bar closes drive the rules (e.g. the 30-second chart for "trail on every 30 s bar"). Same instrument. |
| `rules` | `ManageRule[]`, 1–6 | §9.2, applied in list order at each bar close. |
| `basis` | `{ "entryPrice": number, "stopPrice": number }` | optional; what `{ "r": n }` levels are measured from. Default: with `parentPlanId` the parent's fill and initial stop; otherwise the position's average price and the managed stop price **at Arm** (frozen then, shown on the card). A default basis is stored with the armed state, outside the draft hash. |
| `expiresAt` | Time | optional. **Default: none** — the plan works until the position is flat (`completed`), at most 7 days (D-048). To end the trade at a time, add an `exit_all` rule (e.g. at 16:00). |
| `protectiveStop` | `StopRule` (§3.4) | optional: when the position has **no stop** at Arm, the engine places one by this rule right after the Arm click (qty = position), then manages it (D-048). No stop and no `protectiveStop` → Arm refused `NO_STOP`. |
| `minStopDistance` | `{ "points": number }` \| `{ "ticks": int }` | optional, default `config.minStopDistanceTicks`: a move that would put the stop closer than this to the last price **ends the plan** (M4, D-048). |
| not allowed | `trigger`, `entry`, `stop`, `sizing`, `maxRiskUsd`, `exit` | a management plan has rules, not a trigger. `maxQty` is not used. |

`scale_out` (the old intent, §2.1) becomes the `scale_out` rule; the intent stays accepted as a one-rule shortcut until
T-086 converts it (same card, same checks).

### 9.2 Rules

Each rule has an optional `after: Condition` (§3.1, evaluated on the host chart's closed bar, with `{ "r": n }` levels
from `basis`). The rule is **inactive** until `after` is true on a bar close; then it **latches active** (stays active
even if the condition turns false later). No `after` = active from Arm.

| Rule | Fires | Effect |
|---|---|---|
| `move_stop { "to": PriceExpr }` | once | every managed stop to `to` |
| `breakeven { "offsetTicks": int 0..100 }` | once | every managed stop to `basis.entryPrice` ± offset (toward profit) |
| `trail_stop { "bar": BarSelector, "extreme": "auto"\|"high"\|"low", "offsetTicks": 0..100, "every": 1..50 }` | every `every`-th bar close while active (default 1) | every managed stop to that bar's extreme ± offset (the stop_rule of §3.4) |
| `scale_out { "qty": int ≥ 1 \| "fraction": 0 < f < 1, "at": PriceExpr? }` | once | exit `qty` **at market at the bar close** on which `at` was reached (or when active if no `at`): not a resting limit order at `at`; the card says so. Stops are resized first (§9.4) |

| `exit_all {}` | once, when its `after` is true | closes the whole position at market, then cancels its managed stops once flat (executions, then `Positions` 1 s later); `completed` `EXITED` (D-048). *How: `Account.Flatten` for that instrument vs. an exit order + cancels: a T-088 drill decides.* |
| `scale_in { "qty": int ≥ 1 }` (D-056) | once | add `qty` at market at the bar close, capped by the plan's `maxQty` (the whole position) and the bridge ceiling, and by `maxRiskUsd` for the add at the stop's current price; the stop must be on the right side of the price by the minimum distance, and the daily loss room is checked. When the add fills, the **one** managed stop grows by what filled, at its price; if it cannot grow, the added contracts are closed at market and the plan fails. Needs `maxQty` on a management plan; `maxRiskUsd` is optional (Luis, 2026-10-18: no risk cap by default; without it the add is not risk-capped). A skipped or reduced add is written to `actions[]` (kind `skipped`, text starting `PARTIAL:`) with price, stop, requested size and the numbers behind it. |

`fraction` rounds down, at least 1 and less than the position. The owner's example (2026-09-29): "cover half at 2R and
trail the rest every 3 bars after 3R" → `rules: [ { "scale_out": { "fraction": 0.5 }, "after": { "touch": "at_or_above",
"level": { "r": 2 } } }, { "trail_stop": { "bar": { "extreme_of_last": 3 }, "extreme": "auto", "offsetTicks": 1, "every": 3 },
"after": { "touch": "at_or_above", "level": { "r": 3 } } } ]`; and "exit everything at 16:00" → `{ "exit_all": {},
"after": { "time": { "from": "16:00", "to": "16:05" } } }`.

Owner's example (2026-09-27): "once price reaches 2R, move the stop on each 30-second bar close" →
`hostChartId` = the 30 s chart, `rules: [ { "trail_stop": { "bar": { "bars_ago": 1 }, "extreme": "auto", "offsetTicks": 1 },
"after": { "touch": "at_or_above", "level": { "r": 2 } } } ]`.

### 9.3 Stop moves: the safety rules (checked before every change, M-checks)

| # | Check | If it fails |
|---|---|---|
| M1 | The position still matches `expectedPosition` (side and qty, read twice 1 s apart **off the chart thread**: `Account.Positions` lags fills, DESIGN §6) | `held` `POSITION_CHANGED` + alert |
| M2 | The managed orders are the same set as at Arm (order ids, qty) and each price is where the plan last put it. A **tighter** price (someone moved it toward profit) is accepted as the new baseline. A **looser** price: an ATM-owned stop is put back to the plan's price (the plan overrides the ATM, D-048); a stop the trader moved → `held` `ORDERS_CHANGED` + alert. Other set or qty changes → `held` `ORDERS_CHANGED` | as described |
| M3 | **Only tighten:** long → new stop > current stop; short → new stop < current | skip this move (log); a trail waits for the next bar |
| M4 | The new stop is on the right side of the last price by ≥ `minStopDistance` (per plan, e.g. 3 points) | **the plan ends** `failed` `STOP_TOO_CLOSE` + alert; the stop stays where it was (D-048) |
| M5 | Live bar only, bar after `armedAt` / Continue (§4.2); one plan at a time per account + instrument (T4 lock, shared with entry plans) | not evaluated |

A change uses `ChangeOrder` with the stop's **current** price and qty read live (never a cached copy; a qty change
re-sends the price, DESIGN §6). If NinjaTrader rejects it, the stop stays where it was, the plan goes `failed`
`CHANGE_REJECTED` and an alert fires (D-006). A stop is never cancelled and re-created (a gap with no stop).

**Engine rules (T-085, 2026-09-29):**
- The core engine is pure: `OnBar` returns the actions for a closed bar and never changes state; the state changes only
  in `Applied(action)` after the AddOn confirmed it (a rejected change leaves everything as it was). The plan's own
  moves update the baseline price and the expected qty there, so they never trip M1/M2 on the next bar.
- **Several stop rules on one bar** (e.g. breakeven and a trail): each rule's target is computed; targets that do not
  tighten (M3) are dropped; of the rest, the **tightest one that passes M4** is used. The plan ends `STOP_TOO_CLOSE` only
  when every tightening target fails M4 (a looser valid move is still made).
- `trail_stop.every` N: the trail fires on the bar it becomes active and then on every N-th **judged** bar; bars not
  judged (stale, before Arm/Continue, or already judged) do not count.
- An `after` or level **error** (missing indicator, adapter error): the plan ends `failed` with that code and an alert;
  the stops stay where they are (fail closed).
- Prices are compared in ticks (rounded to the tick) for "only tighten" and the minimum distance.
- Refused at draft (S16) or Arm: a basis with no risk distance (`entryPrice == stopPrice`) when a rule uses `{ "r": n }`;
  a `fraction` scale-out on a 1-contract position; a `protectiveStop` that would fail M4 at Arm.
- Management drafts go through `draft_plan` and `PlanParser` since T-086/T-087 (2026-09-29): the engine exists, dry run by
  default (Controls → Trade management).

### 9.4 Scale-out: order of operations

To never hold more exit qty than position (an oversized stop could **reverse** the position when hit):
0. Write an **action-in-progress marker** to plans.json (the orders, their original qty and prices, the planned exit).
1. Resize the stops **first** to the new position qty (`qty − exit`). Confirm each change.
2. Then send the market exit for `exit` contracts. Confirm the fill (executions, not `Positions`). Clear the marker.
3. If step 1 fails → nothing is sent, `failed` `CHANGE_REJECTED`, alert. If step 2 is rejected → the stops are resized
   back to the full position qty, `failed` `EXIT_REJECTED`, alert.
**Targets are not touched in v1** (D-026 approves resizing stops only): a `scale_out` whose remaining qty would be below
the targets' total is refused at Arm and skipped at the bar (`TARGETS_EXCEED`), unless the owner answers Q6 otherwise.
`qty` must be less than the position (a full exit is not a v1 rule, §9.9 Q5). OCO: a qty change on an OCO leg is
*inferred* to keep the OCO (a T-088 drill); nothing is cancelled (cancelling one leg kills the sibling, DESIGN §6).

### 9.5 Which orders are managed (D-026), and ATM strategies

At Arm the engine lists the working exit orders of the position: **stops** (stop-market / stop-limit on the opposite
side) and **targets** (limits on the opposite side). The card shows each (orderId, type, price, qty) before the Arm
click. Arm refuses (A-checks, below) unless: there is at least one stop, the stops together cover **exactly** the
position qty, **all stops are at one price** (a manual scale-in can leave two stops at two prices: the trader aligns
them first, so "only tighten" and the basis have one reference), and targets together do not exceed it.

**ATM stops (D-048): the plan overrides them, and never loosens.** ATM-owned stops are managed like any other. When
the ATM's own stop strategy moves a stop **tighter**, that becomes the baseline (the plan never moves it back out); when
it moves it **looser** than the plan's price, the plan puts it back at its price at the next bar close. The card says
"this plan overrides the ATM's stop strategy". *Whether an ATM keeps fighting (re-moving the stop) and how to tell an
ATM-owned order: inferred, T-088 drills.* **No stop at all** → `protectiveStop` places one (§9.1).

### 9.6 Lifecycle (differences from §4.1)

`draft` → `armed` → (actions, no state change; each is logged in `actions[]` with bar time, rule, from → to) → end:
`completed` (position flat: seen in executions and confirmed flat 1 s later; or every rule fired and none repeats),
`expired`, `disarmed`, `failed`. `held` for `POSITION_CHANGED`, `ORDERS_CHANGED`, `DATA_DROPPED`, `CHART_RELOADED`
(Continue re-runs the A-checks and re-reads the orders as the new baseline).
- A restart while armed → `disarmed` `BRIDGE_RESTARTED` (the stops stay where they are: safe) + alert.
- **A restart in the middle of an action** (e.g. an F5 between scale-out steps 1 and 2): on load, an action-in-progress
  marker → `failed` `INTERRUPTED` + an alert listing the position and the orders with their original and current qty
  and price: "check your stops". `install-addon.ps1 -Live` and the window warn before a recompile while a management
  plan is armed.
- Plans switched off (D-039) or the Agent switched off → management plans disarmed too; stops stay.
- **Dry mode first** (like §4.1): the engine logs "WOULD MOVE STOP a → b" / "WOULD SCALE OUT n" and changes nothing,
  until the owner switches management to Sim in the window after the drills (T-088).

### 9.7 Checks

- **Static (S, at draft):** S15 `manage` has exactly one of `parentPlanId` / `position`, `rules` 1–6, no `trigger` /
  `entry` / `stop` / `sizing` / `exit`; S16 each rule's fields and ranges; `scale_out.qty` < `expectedPosition.qty`;
  `{ "r": n }` only when a basis exists (parent or position); account kind does not gate management (D-063).
- **Arm (A):** A8 the position exists and matches `expectedPosition`; A9 the exit orders qualify (§9.5); A10 no managed
  order is ATM-owned: allowed, flagged on the card (D-048); A11 one armed management plan per account + instrument, and **no management plan while an
  entry or scale-in plan is armed on that account + instrument (and the reverse at their Arm)**: the other plan would
  change the position and add a stop under it; A12 the parent plan is `filled` and its stop is one of the managed orders.
- **Action (M1–M5):** §9.3.

### 9.8 Agent surface

No new tool: `draft_plan` with `intent: "manage"`; `check_plan` dry-runs the rules on the last bar ("would move the stop
to …"); `get_plan` shows `actions[]`; `disarm_plan` as today (D-040). The agent never arms, moves a stop or exits.
The card shows the rules in words, the managed orders, the basis and, after each action, the last one.

### 9.9 Questions for the owner — answered 2026-09-29 (D-048)

Answers: 1 the plan overrides an ATM's stop and places a stop if there is none, **never loosening**; 2 option C: no
clock, the plan works until the position is flat, with an optional `exit_all` rule (e.g. at 16:00); 3 the scale-out
order stays "stops first, then exit" (a safety detail, not strategy); scale-out by `fraction` and trailing `every` N bars
added for the owner's example; 4 a move closer than the plan's minimum distance **ends the plan**; 5 `exit_all` added;
6 targets untouched in v1 (the owner tightens the stop toward the target; more later).

The original questions:

1. **ATM conflict:** **refuse to arm while an ATM manages the stop**, or "tighter wins" (the plan moves the stop only
   if its stop is tighter than the ATM's; M2 then accepts ATM moves that tightened)?
2. **Expiry:** **the 16:00 cutoff** (as entry plans), or until the position is flat (no clock)?
3. **Scale-out order:** **resize the exit orders first, then exit** (§9.4), or exit first?
4. **A move that cannot be placed** (too close to price): **skip and retry at the next bar**, or fail the plan?
5. **Full exit rule** (`exit_all` when a condition is true): **not in v1** (a stop move is the exit), or add it?
6. **Targets on a scale-out:** **leave them untouched** (a scale-out that would leave more target qty than position is
   refused), or let the plan cut targets too (a change to D-026)?

## 10. Agent execution: bridge-built entry plans and standing conditional exits (implemented)

Source: `EnterNow.cs`, `StaticChecks.cs`, `PlanStore.cs`, `PlansHandler.cs` and `TradeHandler.cs`, checked 2026-10-03.
Implementation is present; the real-order probes remain unverified.

**`enter_position` is a plan.** The bridge builds an `entry` plan, saves it already armed, and arms it with the same code as `arm_plan`
(so A1 to A13 and T0 to T14 apply, F1 to F5 apply, the plan is visible to `get_plan`, `disarm_plan` and the window like any plan):

| Field | Value |
|---|---|
| `name` | "Entry now (agent)" |
| `trigger` | `{ "now": true }` |
| `expectedPosition` | flat |
| `sizing` | `fixed` with the caller's `qty` (or `risk` from the caller's `riskUsd`, only when the trader asked for risk sizing; the size is capped by the ceiling and the cut is reported with `cappedFrom`) |
| `maxQty` | caller's `qty`; risk sizing uses 1000, with the current ceiling applied during sizing |
| `stop` | the caller's `StopSpec`: `price`, `ticks` (a `distance` stop), `usd` (turned into a `distance` stop in ticks when the plan is built, because quantity, tick size and point value are known then) or a plan `StopRule` (`bar_extreme` / `extreme_of_run` on the host chart). **Required: the bridge never invents a stop.** |
| `maxRiskUsd` | caller's value if supplied; otherwise absent. Computed risk is reported at the trigger |
| `armedBy` | `"agent"` |

D-003's "an `entry` must size from risk" is relaxed (D-065) for a plan the bridge builds this way only. The bridge-built plan does not raise the
"new draft" pop-up or Kaze's bubble: it is not a draft for review (`PlansHandler.CreateEnterNow` bypasses the draft announcement; real UI behavior is unverified).

**Dollar stop (`EnterNow.UsdStopTicks`).** With `qty`, `usd` is the loss of the whole position. With `riskUsd`,
`usd` is the distance of one contract and the risk separately determines quantity. Both distances floor to ticks, minimum one.

**New plan facts.** `armedBy` may be `"agent"` (an `arm_plan` call, or a plan built by `enter_position`). `arm_plan` on a plan in state `held` is the
trader's Continue with the same checks (A1 to A7 re-run, A13 last). Plan reasons `REJECTED_BY_AGENT` (`reject_draft`, drafts only, `PLAN_NOT_EDITABLE`
otherwise) and `DISARMED_BY_FLATTEN` (`flatten_account` disarms every armed and held plan of the account). S10, A5, T3 and `LIVE_DISABLED` are deleted (D-063).

**Standing conditional exits are management plans.** "If price reaches the VWAP, take profits" is a `manage` plan armed with `arm_plan` on the
trader's instruction. What exists today (§9, D-051): rule `exit_all` or `scale_out` with `after: { touch: "at_or_above" | "at_or_below", level: { indicator, plot } }`, judged on a **closed bar of the host chart**, with a market exit at that bar's close (not at the touch, not a resting limit). Gaps, stated plainly:
a percent pullback has no primitive (and "10%" is not defined); a tick-level trigger does not exist (a price alert is tick-fast but only notifies);
the position and its protective stop must exist at arm time (A8, A9); one armed management plan per account and instrument (A11), immutable
once armed; any change by another party puts it `held`; the Trade management switch must be on; how `exit_all` closes is the open T-088 drill.
`MANAGER_BUSY` guards direct stop moves, adds and partial exits under the bridge's own armed management plan (D-069),
and cancellation of its managed stop. While an entry plan is triggered, it also guards adds, trims, closes, flattening
and stop moves, plus cancellation of that plan's stop (`TradeGate`, `TradeHandler.ManagerOf`): wait for the plan to end.
