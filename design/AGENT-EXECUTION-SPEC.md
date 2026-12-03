**DRAFT — candidate, pending the owner's review.**

# Agent execution spec (WP-B0a): owner-directed orders on every account, Observation Mode

Written 2026-10-03 against `pc/phase-1` @ `baf9408`; **revised 2026-10-03 (rev 2)** for the owner's later answers (one behavior on every
account, strategies are manual buttons, daily-loss toggle, restart, size and stop, conditional instructions).
**Spec only: no code, nothing installed, NinjaTrader not touched.**
Everything the spec says about NinjaTrader's behaviour is *inferred* or *unverified* unless a file path says it was read.
C# described here is unchecked until NinjaTrader compiles it; the type-check script proves signatures only.

Inputs: the owner's decisions as relayed for WP-B0a (numbered R1–R8 below), the desk agent's execution plan v2 (capability
matrix, account model, work packages, command routing), the bridge decisions D-001, D-020, D-039, D-040, D-041, D-050, D-056, D-058, D-060, D-061, `API.md` §5.8/§5.10/§10,
`TOOLS.md` (incl. T-138 Kaze lines), `PLANS.md`, and the code named in §1.

| # | Requirement (owner) |
|---|---|
| R1 | The desk agent may do everything the owner could do at the computer, **on his explicit instruction**: arm a named draft, immediate entry, add, scale out, close a position (part or all), flatten an account, cancel an order, move / tighten / loosen a stop, disarm, reject a draft. Disarm plan, reject draft, cancel order and close position are four distinct operations. Observation Mode can call none of them. |
| R2 | **(rev 2, replaces the per-account live switch)** One behavior on every account: Sim, Playback, live, and any kind NinjaTrader reports. No live gate, no refusal by account kind, no "unknown" kind, no test phase enforced by code. The owner is the last guard; the remaining nets are the ceiling, `requestId` + ledger + reconciliation, outcome states, the read-back and the Agent switch. |
| R3 | No confirmation prompts on the agent side; the bridge is the safety net: idempotency (`requestId`), state reconciliation, clear outcome states (a submitted order is not a fill), no silent account switch, size ceiling enforced. |
| R4 | **(rev 2)** The trader's sync strategy is only a set of manual buttons. The agent may manage, close, flatten or change the stop of any position under any strategy, on his instruction. No ownership detection, no ownership-based refusal. |
| R5 | Every entry operation REQUIRES an explicit stop supplied by the caller. The bridge never invents a stop. Ultra's default stop stays Ultra-only; the agent never sends `ultra:true`. |
| R6 | `maxQtyCeiling` is a bridge setting the owner changes himself (about 10 for testing). Semantics, reporting, where he sets it; the agent never changes it. |
| R7 | Observation Mode: a second MCP server instance with an observer profile (read + draft + alert tools + a new silent-notice tool). |
| R8 | No renaming a tool or route to dodge the forbidden-names or route tests; amend those tests openly, by an explicit list. |
| R9 | Daily-loss guard: a persisted per-account on/off setting the owner flips in Settings. Off means trading needs no limit and the guard does nothing. |
| R10 | Restart: settings persist, nothing resets his permission; the agent re-reads positions and orders and continues. |
| R11 | Size: entry tools take an explicit quantity (the default of 1 is the agent's, not the bridge's); every entry still requires an explicit stop; risk-sizing only when he asks. |
| R12 | Conditional instructions ("if price reaches the VWAP, take profits") are standing conditional exits: manage plans armed through `arm_plan` on his instruction. |

---

## 0. Summary of the design

- **Eleven new MCP tools** (names in §2): `arm_plan`, `reject_draft`, `enter_position`, `scale_in_position`,
  `scale_out_position`, `close_position`, `flatten_account`, `cancel_order`, `move_stop`, `get_action_result`, `send_notice`.
  Nine of them are execution tools; two (`get_action_result`, `send_notice`) change no order.
- **Three tool profiles** of the same MCP server: `standard` (today's 40 tools, the default), `trader` (standard + the nine
  execution tools + the two helpers), `observer` (a positive allow-list, §5). Money tools are opt-in by profile, so
  existing clients are not silently given execution.
- **Route choice.** Entries go through the plan engine (a bridge-built "enter now" plan, armed in the same call) because
  its trigger checks and its F1–F5 fill rules (entry, then a stop sized to the fill, flatten if the stop is refused) already
  exist and are tested. Arm and reject are plan operations. Add, scale out, close, flatten, cancel and stop moves are
  **immediate**: direct primitives in `OrderGateway.cs`, reusing the existing `Manage*` primitives.
- **Safety net in C#, not in the prompt.** A request ledger (`requestId`), one pure gate that decides the same way for every
  operation **on every account**, a ceiling the owner sets in the window, the Agent switch, `expectedPosition` on every call that
  touches an open position, and the daily-loss guard when the owner has it on. **There is no live gate and no account-kind
  logic**: `OrderGateway`'s old `Guard` (refuse non-Sim) is removed (§3).
- **Strategies are not special.** No ownership detection, no ownership-based refusal (§4). Conditional instructions are manage plans
  armed through `arm_plan` (§4.2, with the gaps listed).
- **What the owner controls now** (§3): the ceiling, the daily-loss toggle and limit, the Agent switch (and the existing Plans and
  Orders/Manage switches). All persist across restarts.
- **No new money path outside `OrderGateway.cs`.** Everything else (handlers, ledger, window code) only calls it.

---

## 1. Verified current state

Read in the worktree at `baf9408`. "Verified" = read in code or tests; "inferred" = from a doc or a name.

### 1.1 Which operations exist today

| Operation | Today | Where (verified) |
|---|---|---|
| Draft / check / disarm / disarm-all / discard | MCP tools `draft_plan`, `check_plan`, `disarm_plan`, `disarm_all_plans`, `discard_draft` | `mcp-server/src/tools/plans.ts`, `switches.ts` |
| Arm a draft | **No route, no tool.** In-process only: `PlansHandler.ArmFromWindow(planId, revision, hash)` (window Arm and pop-up Approve) and `UltraArm` (when the owner's Ultra switch is on and `draft_plan` carried `ultra:true`) | `addon/AddOns/AgentBridge/PlansHandler.cs` |
| Reject a draft | **No route.** `PlansHandler.RejectFromWindow` → `PlanStore.Reject` → `cancelled REJECTED_IN_WINDOW` (drafts only, else `PLAN_NOT_EDITABLE`) | `PlansHandler.cs`, `core/src/Plans/PlanStore.cs` |
| Enter now | Only as a plan whose whole trigger is `{ "now": true }` (D-060), judged at once when armed (`TriggerChecks.IsNow`, `PlanEngine.EvaluateNow`) | `core/src/Plans/Engine/TriggerChecks.cs`, `mcp-server/src/schemas/plan.ts` |
| Add / scale out / close / stop moves | Only as management rules or plan intents, evaluated on the host chart's bar close (`ManageRunner`, `ManageEngine`); a stop never loosens | `ManageRunner.cs`, `PLANS.md` §9 |
| Flatten account | Only the D-041 backstop (`OrderGateway.CloseAccount`: per instrument `CancelAllOrders` then `Flatten`) | `OrderGateway.cs`, `DailyLossWatch.cs` |
| Cancel an order | Nothing for the agent. Plan code cancels its own orders (`Kill`, `ManageCancelStops`) | `OrderGateway.cs` |

All order calls live in `OrderGateway.cs` (header comment says so; the order grep matches that file only).
Its direct primitives, all behind `Guard(account)`: `Send`, `Resize`, `MoveStop`, `Kill`, `CloseAccount`; and the
confirm-and-wait wrappers used by `ManageRunner`: `ManageMoveStops`, `ManageResizeStop`, `ManageExit`, `ManageAdd`,
`ManagePlaceStop`, `ManageCancelStops` (they wait up to 3 s for NinjaTrader to confirm a change, up to 5 s for an exit or add
to fill, honour `Faults()` and return `why` strings). The scale-out order of steps (resize the stop first, then exit, with
a restore step) sits in `ManageRunner`/`Run`, not in those primitives.

### 1.2 Account kind and the live guard (all of it is removed by §3)

- `AccountsHandler.Kind(account)` (verified): `Provider.Simulator` or `Provider.Playback` → `"sim"`, **anything else → `"live"`**.
  There is no third value; "unknown is live" is by construction. (API.md §5.3 says the same.)
- `OrderGateway.Guard(a)` (verified): `if (!IsSimAccount(a)) throw LiveRefusedException`. It sits under every primitive
  and under `CloseAccount`. Other order-path sites of `IsSimAccount`: `OrderGateway.Start` (plan trigger),
  `ManageRunner.cs:110` and `:224`, `DailyLossWatch.cs:137` and `:148`. Cosmetic sites that must **not** change: the Kaze slash
  `EventSources.cs:175` (D-049, a live fill never animates) and the card label `PlanCards.cs:406`.
- Core plan gates (verified): `BridgeConfig.AllowLive` (bool in `bridge.config.json`, hand edit, read at start) gates
  S10 (`LiveChecks.cs:50`), A5 (`ArmChecks.cs:59`) and T3 (`TriggerChecks.cs:210`), all with code `LIVE_DISABLED`.
  Because `OrderGateway.Guard` refuses live whatever `allowLive` says, `allowLive: true` alone does nothing today.
- Fault injection (`BridgeConfig.Faults`, `OrderGateway.Faults()`): documented as honoured only on Sim/Playback; §3.2 makes it
  account-independent (the owner sets it by hand for drills).

### 1.3 Switches

`core/src/Control/Switches.cs` (`switches.json`): `agent`, `plans`, `orders` (`sim`|`dry`), `manage` (`sim`|`dry`). Only the
window sets `orders`/`manage`/turns anything on (`TurnPlansOn`, `ResumeAgent`, `SetOrdersSim`, `SetManageSim`); the agent can
only switch off (`PauseAgent`, `TurnPlansOff`). Agent off turns Plans off with it (D-039). While the Agent is off every
route but `GET /v1/status`, `POST /v1/agent/pause`, `POST /v1/plans/disarm-all`, `POST /v1/ultra/off` answers
`423 AGENT_PAUSED` (`Routes.AnswerWhilePaused`). "Dry" is honoured by the plan engine (`PlanEngine.OrdersOn()`), not by `Guard`.

### 1.4 The ceiling

- `BridgeConfig.MaxQtyCeiling` (verified): default 1; `null` in the file = no ceiling (`NoCeiling`, D-061); otherwise 1–50.
  Read once at start from `bridge.config.json`. The runbook says a change needs a reload (`design/PENDING-TESTS.md`: "Config
  edits are yours, by hand … then say reload"; a reload disarms armed plans). **No window control exists** (the window only
  prints it: `BridgeWindow.cs:1147`).
- Enforcement today: S11 is a *warning* when `maxQty > ceiling` (`LiveChecks.cs:125`); at trigger the engine **reduces** the
  qty to `min(maxQty, ceiling[, sizing.maxQty])` and records `cappedFrom` (`TriggerChecks.cs:315`, D-017); a management plan's
  scale-in never grows past it (`ManageRunner.Ceiling`, D-056).
- `propose_setting_change` (verified, `mcp-server/src/tools/settings.ts`, `SettingsHandler.cs`) proposes **NinjaTrader**
  platform options and hot keys from an owner allow-list of `Config.xml`/`UI.xml` elements, applied offline with NinjaTrader
  closed. The ceiling is a bridge setting, not one of those. See §2.6 for the recommendation.

### 1.5 Daily loss today, and what blocks an account with no limit

`DailyLossWatch` (verified): per account with a limit, once a second. At the limit: `BlockNow` → plans on the account
disarmed, one alert, and **only when `OrderGateway.IsSimAccount`** every working order cancelled and every position closed
(`Block`, `CloseAccount`); a position that appears later on a blocked **Sim** account is closed (`KeepClosed`). On a live
account it only alerts ("It is NOT closed by the bridge … Close your positions yourself now") and `KeepClosed` returns at once.
Unreadable P&L blocks entries and closes nothing. A8/T16 ask `DailyLossWatch.CanRisk`. The guard runs whatever the Agent,
Plans and Orders switches say. The limits are in `risk.json` as `{ "dailyLossLimitUsd": { "<account>": n } }` (`RiskSettings`,
strict: an unknown key makes the whole file unreadable, "no limits loaded"); the window edits them in the **Controls** tab.
**Finding (verified in `core/src/Risk/DailyLossGuard.cs`):** an account with **no limit is not blocked** by the daily-loss guard
(`CanRisk` returns true when there is no limit; `Update` returns `None`). Only an *invalid* limit (≤ 0, hand-edited) refuses entries.
The owner reports that with no limit set he cannot trade; the code that explains that on his live account is the non-Sim refusal
(§1.2: `Guard`, S10, A5, T3), not the daily-loss guard. **Unverified:** reproduce on Sim with no limit and read the refusal code.

### 1.6 Orders and positions as the agent sees them

- `GET /v1/orders` rows carry `name` (verified). `origin` is documented as `plan:<id> | atm | strategy | manual | unknown`
  but `AccountsHandler.Origin` (verified) returns **only `atm` (names `Stop<n>`/`Target<n>`) or `unknown`**. Plan orders are
  named `AB:<planId>:E|S|X` (verified, `OrderGateway`). So **the order `name` is the only reliable ownership signal today.**
- `ChartReloader.HasStrategy(ChartControl)` (verified) reads `ChartControl.Strategies`: the bridge can tell that a chart runs
  a strategy. Whether the strategy's name, enabled state or account are readable is **unverified**.
- Event types today (verified in API.md §5.4 and `fake/state.ts`): `bar.closed`, `execution`, `position.changed`,
  `order.changed`, `connection.changed`, `helper.changed`, `drawing.changed`, `plan.changed`, `setting.proposal.changed`,
  `alert.triggered`. No action event.

### 1.7 Plan rules that shape the entry route

- An `entry` plan must size from risk (D-003; verified in `mcp-server/src/schemas/plan.ts`: "An entry plan sizes from risk")
  and needs `maxRiskUsd`. `fixed` sizing exists but is allowed for `scale_in` only. So today an agent cannot ask for "exactly N
  contracts" with a named stop price without doing risk arithmetic itself.
- A `scale_in` plan grows its parent's stop; a `scale_out` plan needs `parentPlanId` and the stop `AB:<parent>:S`
  (`T15 STOP_NOT_OWNED`). Neither fits a position the plan engine did not open.
- Trigger checks T0–T14 and fill rules F1–F5 (PLANS.md §5.2): T6 position must match `expectedPosition`; T7 an entry
  needs **no** working orders on account + instrument; F3 the stop must be Accepted/Working within 3 s or the filled qty is
  flattened; F4 an entry not fully filled in 5 s has its remainder cancelled.

### 1.8 MCP server

- 40 tools registered (`mcp-server/src/tools/*.ts`). `result.ts run()` (verified): a tool that changes something is **never**
  retried automatically; reads retry once on `TIMEOUT`/`CHART_LOADING`/`NT_NOT_READY`. `BridgeClient` default timeout 10 s;
  it retries once on `401` after re-reading `session.json` (safe: a 401 never reaches a handler).
- `server.ts` hard-codes the server name `nt8`; no profile concept exists.
- There is **no request idempotency key** anywhere (grep of `mcp-server/src`).
- Kaze lines (T-138): every registered tool needs a `{tool, present, past}` entry in `shared/vectors/avatar/tool-phrases.json`
  **and** a row in `core/src/Avatar/AvatarPhrases.cs`; lines ≤ 48 chars, `^[A-Z].*\.$`, no underscores/braces/plan ids, no word
  matching `\b[A-Z]{2,}\b` (acronyms), no technical words (`api|json|http|https|url|mcp|route|routes|endpoint|payload|schema|tool|tools|id|ids`)
  (`mcp-server/test/unit/avatar-phrases.test.ts`).
- `AvatarCalls.Classify` (verified): every non-`GET` request except `POST /v1/plans/check` and the plan draft routes is a
  `Change`; `GET /v1/events` is `None`. So a new POST route would make Kaze say the generic tool line, not custom text.

### 1.9 The fake bridge

`mcp-server/src/fake/*` (verified): same routes and envelopes as API.md, data from `shared/vectors/wire/*.json`
(`accounts.json` has **only `Sim101`, kind sim**; no live-kind account). `FakePlans` has no engine: tests move plans with
`armForTest`/`moveForTest`; there is no order book, no fills, no `{now:true}` handling. Switch state is in-memory with
`resumeAgentForTest`/`plansOnForTest` hooks standing in for the owner's clicks. `--world` does not exist (only `--port`).

### 1.10 Tests that pin the old rules (found by grep)

`mcp-server/test/unit/forbidden-tools.test.ts`; `mcp-server/test/unit/tools-plans.test.ts:341`;
`mcp-server/test/contract/phase4-drafts.test.ts:170`; `core/tests/Http/RouteGuardTests.cs` (route count 40, the three
"guard catches" samples, the "unapproved handler" sample); `Routes.cs` (`ForbiddenStarts`, `ReadExceptions`);
`core/tests/Plans/{ArmChecksTests,LiveChecksTests,EngineTests}.cs`, `core/tests/Config/ConfigTests.cs`,
`core/tests/Wire/FakeData.cs`, `shared/vectors/wire/status.json` (all mention `allowLive`); the annotations table and
description-match tests (`annotations.test.ts`, `forbidden-tools.test.ts`); both Kaze phrase files and their tests;
`core/tests/Http/RouteGuardTests.ErrorCodesMatchApiDoc` (every new code in API.md §4 and `ErrorCode.All`). Full amend list: §7.

---

## 2. Operations

### 2.1 Common contract (applies to every execution tool)

**Naming and layering.** Tools are `verb_noun`, strict zod objects, in `mcp-server/src/tools/execution.ts` (new file).
Routes are named for what they do and listed explicitly in the route test (R8). They are registered only in the `trader`
profile (§5).

**`requestId`.**
- Required on `arm_plan`, `enter_position`, `scale_in_position`, `scale_out_position`, `close_position`,
  `flatten_account`, `cancel_order`, `move_stop`. Not on `reject_draft` (state-based, naturally idempotent), nor on the reads.
- **Supplied by the agent, never generated by the MCP server or the bridge** (a generated id would turn a retry into a new
  action). Format `^[A-Za-z0-9._:-]{8,64}$`. Recommended: one stable id per utterance and operation (e.g.
  `<utterance>-<operation>`); reusing an id for a different operation is an error, not an accident to be tolerated.
- Authority is the **bridge ledger** (`actions.json`, atomic file, core `RequestLedger`). Row = `{ requestId, actionId,
  tool, canonicalBodyHash, state, sent, result, createdAt, updatedAt }`. Retention 48 h or 5000 rows.
- Same id + same canonical body → the stored result, `replayed: true`, **no new action**, also while the first call is still in
  flight (it answers `pending` with the first call's identifiers).
- Same id + different body → `409 REQUEST_ID_REUSED`, nothing done, **unless the stored row was never pinned** (the first
  call was refused before sending): then the new body simply replaces the row.
- **A refusal before anything was sent is not pinned.** If the call was refused by the gate (nothing reached NinjaTrader, no
  plan armed), a retry with the same id and body is evaluated afresh. (Otherwise the owner flipping a switch and the agent
  saying "again" would replay the old refusal.) The row is pinned once `sent` is `yes` or `maybe`.
- **After a NinjaTrader or bridge restart** every row still in `requested`/`accepted`/`pending` becomes `unknown` with
  reason `BRIDGE_RESTARTED` (same pattern as `BRIDGE_RESTARTED`/`INTERRUPTED` for plans). The ledger is **persisted**, so a
  replay after a restart returns that, never a second execution.

**Result shape** (`ActionResult`, all execution tools; also the body of `get_action_result`):

```ts
{
  requestId: string, actionId: "t_0007",          // actionId: bridge counter, like p_0001; t_ avoids the alert ids a_
  action: "arm_plan" | "enter_position" | "scale_in_position" | "scale_out_position" | "close_position"
        | "flatten_account" | "cancel_order" | "move_stop",
  state: "requested" | "accepted" | "pending" | "completed" | "rejected" | "unknown",
  final: boolean,                                  // false for requested/accepted/pending; true otherwise
  sent: "no" | "yes" | "maybe",                    // did anything reach NinjaTrader / was a plan armed
  replayed: boolean,
  account: string, instrument: string | null,
  refs: { planId: string | null, orderIds: string[] },
  fill: { requestedQty: number, filledQty: number, avgPrice: number | null, partial: boolean } | null,
  stop: { orderId: string, price: number, qty: number, state: string } | null,
  before: object | null, after: object | null,     // op-specific facts (stop price old/new, position qty old/new)
  reason: { code: string, message: string } | null,
  warnings: string[],                              // e.g. "UNPROTECTED", "STOP_LOOSENED", "QTY_CAPPED_TO_CEILING"
  observedAt: Time
}
```

**Outcome states (R3).**

| State | Means |
|---|---|
| `requested` | Ledger row written, not yet handed to NinjaTrader (only seen during the instant of the call, or via `get_action_result`). |
| `accepted` | NinjaTrader acknowledged the order(s) (Accepted/Working) or the plan is armed. Nothing is filled/finished yet. |
| `pending` | Sent and waiting past the call's wait budget: unacknowledged, partly filled and still working, or the stop is not yet confirmed. **A submitted order is not a fill: an entry is `pending` or `accepted` until an execution shows the fill.** |
| `completed` | The intended end state was observed (see per-tool table). |
| `rejected` | Refused by the gate before sending (`sent: no`, as an HTTP error, §2.1 below) or NinjaTrader rejected/cancelled it with nothing done (`sent: yes`, HTTP 200, `reason`). |
| `unknown` | The bridge cannot say (no terminal evidence within its confirm window, NinjaTrader disconnected, restart). `sent: maybe`. The agent reconciles (below). |

**HTTP and tool mapping.** A gate refusal before sending is an error envelope with the code (§2.8) and is also written to
the ledger (not pinned). Everything after sending is `200` with `data = ActionResult`. The MCP tool returns
`isError: true` for `rejected` and `unknown` (full `ActionResult` JSON in the text so the model cannot miss it) and
`isError: false` for the other four states.

**Wait budgets** (handler, worker thread, then the answer goes out with whatever state was reached; the work goes on):
arm 2 s · enter 8 s (F4 5 s + F3 3 s) · scale in/out 8 s · close 6 s · flatten 8 s · cancel 3 s · move stop 3 s. The MCP
client timeout for execution tools is the budget + 4 s (not the 10 s default), so the client never gives up before the bridge.
Later transitions are visible through `get_action_result` and the new event `action.changed`
(`{ requestId, actionId, action, state, final, account, instrument, planId, orderIds, filledQty }`, API.md §5.4).

**Timeouts, reconnect, duplicates (what the agent and the MCP server do).**
1. Transport failure or `TIMEOUT` on an execution tool: the MCP server does **one** reconcile read, `GET
   /v1/trade/results/{requestId}` with the same id. Found → that result. `404 REQUEST_NOT_FOUND` (never arrived) → it re-sends
   the same POST once with the same id (safe because of the ledger). Still no answer → tool error `OUTCOME_UNKNOWN`
   (MCP-side code, like `BRIDGE_UNREACHABLE`), message: "State unknown. Do not send it again with a new id. Read
   positions and orders, then say what you found." This **amends** TOOLS.md §0 "tools that change something are never
   retried automatically": execution tools retry exactly as above, and only because the bridge dedupes.
2. The agent's own reconcile for `pending`/`unknown`/`OUTCOME_UNKNOWN`: `get_action_result`, then `get_positions` +
   `get_orders` (+ `get_plan` for entries/arms), and report the facts. It never re-sends under a **new** `requestId` unless the
   reconciled state shows the action did not happen and the owner confirms in words.
3. An MCP-server restart or an agent-session reconnect never replays a call: the agent holds no queue; the same id is the only
   way an old action is ever answered again.
4. A bridge restart mid-action: row becomes `unknown BRIDGE_RESTARTED`; the event cursor answers `gap: true`; the agent re-reads
   state (existing behaviour, API.md §5.4).

**The gate: one order of checks for every execution operation** (first failure wins; one pure function in core,
`TradeGate.Decide`, mirrored by the fake through shared vectors, §6.4):

| # | Check | Code (HTTP) | Applies to |
|---|---|---|---|
| 1 | Agent switch on (router, before the handler) | `AGENT_PAUSED` (423) | all |
| 2 | Ledger: same id seen? replay / `REQUEST_ID_REUSED` | 409 | all with `requestId` |
| 3 | Arguments valid (zod in TS; the same rules in C#) | `INVALID_ARGUMENT` (400) | all |
| 4 | Account exists, connected | `ACCOUNT_NOT_FOUND` (404), `ACCOUNT_NOT_CONNECTED` (409) | all |
| 5 | *(no check by account kind: Sim, Playback, live and any kind NinjaTrader reports pass the same way)* | | |
| 6 | Orders switch is not dry, else `ORDERS_DRY` (409). Every direct operation and `enter_position` honours dry mode (drills). `arm_plan` does not: a plan armed in dry mode runs and ends `DRY_RUN_WOULD_ENTER`, exactly as the owner's own click does today. | 409 | enter, scale in/out, close, flatten, cancel, move stop |
| 7 | **Risk-increasing ops** (arm, enter, scale in, loosening a stop): Plans switch on → else `PLANS_OFF` (409) | | arm, enter, scale in, `move_stop` that loosens |
| 8 | **Risk-increasing ops**: daily-loss room, **only when the owner has the guard on for that account** (§3.4): blocked → `DAILY_LOSS_LIMIT` (409); guard off → skipped; risk-reducing ops are allowed on a blocked account | | same as 7 |
| 9 | **Risk-increasing ops**: ceiling (§2.6) → `QTY_ABOVE_CEILING` (422) | | enter, scale in, arm (via plan) |
| 10 | State: `expectedPosition` match (`POSITION_MISMATCH` 409), `ACCOUNT_MISMATCH`, an armed management plan of the bridge on that position (`MANAGER_BUSY`, §2.4), stop side/distance, ambiguity. **No check on who or what else manages the stop.** | 409 | per tool |
| 11 | Send (through `OrderGateway`), wait, answer | | |

Risk-reducing operations (cancel, close, flatten, scale out, tightening a stop) skip 7–9 and stay allowed whenever the Agent is
on and Orders is not dry. Risk-increasing is defined by the **effect on exposure or protection**,
not by the tool name (a stop move that widens the stop is risk-increasing).

Fault injection (`rejectEntry`, `rejectStop`, `rejectChange`, `rejectExit`, `delayStopAckMs`, set by the owner by hand in
`bridge.config.json` for drills) is honoured on **any** account: one behavior everywhere. The bridge writes a startup warning line in
Activity while any fault is set, so a forgotten drill setting is visible.

### 2.2 Operation table

All tools: server `nt8`, profile `trader` only. "Layer" = who enforces. Every tool works on **every account**. Kaze lines ≤ 48 chars, T-138 rules.

| Tool | Route | Immediate / plan | Accounts | Layer | Returns | `completed` means | Kaze present / past |
|---|---|---|---|---|---|---|---|
| `arm_plan` | `POST /v1/plans/{planId}/arm` | **plan**: `PlansHandler.ArmFromWindow` (A1–A13, daily-loss room when the guard is on, Plans on). Same code path as the owner's Approve click; `armedBy: "agent"`. On a plan in state `held` it is the owner's Continue (`ContinueFromWindow`, same checks), so a held management plan can be resumed on his instruction | every | TS: shape. C#: everything | planId, revision, state | plan `armed` | "Arming a plan at your request." / "Plan armed at your request." |
| `reject_draft` | `POST /v1/plans/{planId}/reject` | **plan**: `PlanStore.Reject` → `cancelled REJECTED_BY_AGENT` | every | C# | plan | plan `cancelled` | "Rejecting a draft plan." / "Draft plan rejected." |
| `enter_position` | `POST /v1/trade/enter` | **plan** (bridge builds an enter-now plan, saves and arms it in one call; `EvaluateNow`) | every | TS shape; C# gate + engine | actionId, planId, orderIds, fill, stop | entry filled **and** the stop is Accepted/Working (plan `filled`); partial fill after 5 s = `completed` with `fill.partial: true` | "Sending your entry." / "Entry sent. Checking the fill." |
| `scale_in_position` | `POST /v1/trade/scale-in` | **immediate**: `ManageAdd` then `ManageResizeStop` (D-056 rules) | every | C# | fill, stop | add filled and the one stop grown to the full position | "Adding to your position." / "Add sent. Checking the fill." |
| `scale_out_position` | `POST /v1/trade/scale-out` | **immediate**: resize the stop first, then `ManageExit`, restore on failure (PLANS §9.4 order) | every | C# | fill, stop | exit filled, stop = remaining qty | "Taking some off your position." / "Partial exit sent. Checking it." |
| `close_position` | `POST /v1/trade/close` | **immediate**: all → per-instrument cancel-all + flatten (the NinjaTrader close, as `CloseAccount` does per instrument); part → like scale out | every | C# | fill, `cancelledOrders` | position flat (all) or reduced by qty (part) | "Closing your position." / "Close sent. Checking it." |
| `flatten_account` | `POST /v1/trade/flatten` | **immediate**: `CloseAccount` semantics for the named instruments, or every instrument; also disarms armed/held plans of that account (§10 default) | every | C# | cancelledOrders, plansDisarmed | no position, no working order on the account | "Closing everything on the account." / "Close sent for the whole account." |
| `cancel_order` | `POST /v1/trade/cancel-order` | **immediate**: `Kill` | every | C# | order state | order `Cancelled` | "Cancelling an order." / "Cancel sent. Checking it." |
| `move_stop` | `POST /v1/trade/move-stop` | **immediate**: `ManageMoveStops` (or `ManagePlaceStop` when `createIfMissing`) | every | C# | before/after stop price, `direction` | stop Working at the new price | "Moving your stop." / "Stop change sent. Checking it." |
| `get_action_result` | `GET /v1/trade/results/{requestId}` | read | every | C# | `ActionResult` | n/a | "Checking what happened." / "Result checked." |
| `send_notice` | `POST /v1/notices` | display only (§5.3) | n/a | TS + C# (same rules) | `{ shown, expiresInMs }` | n/a | "Leaving you a quiet note." / "Note left for you." |

(`discard_draft` stays: it **deletes** a draft. `reject_draft` ends it as `cancelled`, archived like any ended plan, with a
reason the agent and the card show. Distinct from `disarm_plan`, `cancel_order` and `close_position`.)

**Why plan for entry, immediate for the rest.** Entry-with-stop is the one operation with a dangerous gap (position open,
stop not yet working). The F1–F5 rules close it and are unit-tested in `core`. Re-implementing them in a second path
would add risk. The immediate operations act on positions and orders that already exist and have no such gap; they reuse
primitives already exercised through `ManageRunner`. A management plan (bar-close latency up to a bar) and a `scale_in`/`scale_out`
plan (needs a plan-owned stop) cannot serve "do it now" on arbitrary positions. Considered and rejected.

### 2.3 Arguments (zod-style)

Shared:

```ts
const RequestId = z.string().regex(/^[A-Za-z0-9._:-]{8,64}$/);
const Account   = z.string().min(1).max(200);                   // required on every execution tool: the bridge never defaults it
const Instrument= z.string().min(1).max(200);                   // FullName, e.g. "MNQ 12-26"
const Side      = z.enum(["long", "short"]);
const Qty       = z.number().int().min(1).max(1000);
const ExpectedPosition = z.object({ side: Side, qty: Qty }).strict();   // what the agent just read; mismatch refuses (D-004 pattern)
```

```ts
arm_plan:           { requestId, account, planId: PlanId, revision: z.number().int().min(1), hash: z.string().regex(/^[0-9a-f]{12}$/) }
                    // revision and hash come from draft_plan's answer; the account must equal the plan's account (ACCOUNT_MISMATCH)
reject_draft:       { planId: PlanId }

enter_position:     { requestId, account, instrument, hostChartId: z.string().regex(/^c\d+$/),
                      side: Side,
                      qty: Qty.optional(),                                   // exactly one of qty / riskUsd. The agent applies his default of 1; the bridge has no default size
                      riskUsd: z.number().positive().optional(),             // only when the trader asks for risk sizing: qty = floor(riskUsd / (stop distance x point value)), capped by the ceiling (reported), SETUP_OVERSIZED when < 1
                      stop: StopSpec,                                        // REQUIRED, see §2.5; no default, no fallback
                      maxRiskUsd: z.number().positive().optional() }         // optional extra cap on qty x stop distance x point value

scale_in_position:  { requestId, account, instrument, qty: Qty, expectedPosition: ExpectedPosition,
                      expectedStopPrice: z.number().positive() }             // the single working protective stop the agent read; it is grown, not moved

scale_out_position: { requestId, account, instrument, qty: Qty, expectedPosition: ExpectedPosition }   // qty < position qty, else use close_position

close_position:     { requestId, account, instrument, qty: Qty.optional(), expectedPosition: ExpectedPosition }   // qty omitted = the whole position

flatten_account:    { requestId, account, instruments: z.array(Instrument).min(1).optional() }   // omitted = every instrument with a position or working order

cancel_order:       { requestId, account, orderId: z.string().min(1), expectName: z.string().min(1).optional() }

move_stop:          { requestId, account, instrument, expectedPosition: ExpectedPosition,
                      to: z.union([ z.object({ price: z.number().positive() }).strict(),
                                    z.object({ breakeven: z.literal(true), offsetTicks: z.number().int().min(0).max(100).optional() }).strict() ]),
                      expectedStopPrice: z.number().positive().optional(),   // required unless createIfMissing
                      orderId: z.string().optional(),                        // required when two stop orders are working (STOP_AMBIGUOUS)
                      allowLoosen: z.boolean().optional(),                   // default false; see below
                      createIfMissing: z.boolean().optional() }              // default false: place a stop for the whole position when none works

get_action_result:  { requestId }
send_notice:        { text: z.string().min(1).max(48) }
```

All objects `.strict()`. Free numbers are copies of what the agent read from the bridge (`get_positions`, `get_open_risk`,
`get_orders`); the bridge compares them with live values and refuses on mismatch (`POSITION_MISMATCH`, `STOP_CHANGED`).

### 2.4 Per-operation behaviour

**`arm_plan`.** Calls `PlansHandler.ArmFromWindow(planId, revision, hash)`: the very same A1–A13 checks, daily-loss arm check,
Plans switch, management preparation and `EvaluateNow` for `{now:true}` plans as the owner's click. `armedBy = "agent"` (the
card shows "armed by the agent on your instruction", so the owner can tell; shown in `get_plan`). A changed revision or hash
→ `409 REVISION_MISMATCH` (the owner's rule: approval binds to one exact revision). `completed` is "armed";
what the plan then does is the plan's lifecycle (`plan.changed` events, `get_plan`).
Allowed while `orders` is dry (a dry plan runs and ends `DRY_RUN_WOULD_ENTER`), unlike the direct tools; this matches the
owner's click today. D-060 Ultra stays as is and is unaffected: the agent never sends `ultra:true` (R5).

**`reject_draft`.** `PlanStore.Reject` with the new reason `REJECTED_BY_AGENT`. Only drafts (`PLAN_NOT_EDITABLE` otherwise).
No ledger id. Not available to the observer profile.

**`enter_position`.** One path, the plan engine. The bridge builds an `entry` plan: `name "Entry now (agent)"`, trigger `{ now: true }`,
`expectedPosition flat`, `hostChartId` as given, sizing **fixed** `qty` (or risk sizing from `riskUsd` when the trader asked for it;
see §8: D-003 relaxed for plans created this way only), `maxQty = qty`, the stop from `StopSpec` (§2.5; `usd` is turned into a
`distance` stop, in ticks, **when the plan is built**, because qty, tick size and point value are known then), `maxRiskUsd` as
given or the computed risk at the trigger (reported, not capped). The plan is saved **already armed** and armed by the same code as
`arm_plan` (so A1–A13 and T0–T14 apply, including T6 flat, T7 no working orders, T8–T10 stop, T13 risk, T14 fresh price, F1–F5).
The bridge-built plan skips the "new draft" announcement (D-056 pop-up and Kaze bubble): it is not a draft for review. How the
announcement is hooked today is **unverified** (`PlanPopup`); B3b must check it, and the same for the pop-up of a draft that
`arm_plan` arms (it should close). The result carries `planId` (so `get_plan`, `disarm_plan` and the window show it like any plan)
and `orderIds` as the engine names them (`AB:<planId>:E/S/X`).
Outcome mapping: armed and entry sent → `accepted`; entry unfilled / stop unconfirmed after the wait → `pending`; entry filled and
stop Accepted/Working → `completed`; partial fill after 5 s → `completed` with `fill.partial: true`; `ENTRY_REJECTED`, T-check cancel,
`STOP_REJECTED`/`STOP_UNPLACEABLE` (position flattened by F3) → `rejected` with the plan's code and
`warnings: ["FLATTENED_BY_STOP_RULE"]` when F3 closed it; no terminal evidence → `unknown`.
Over the ceiling (explicit `qty`) → refused before arming (`QTY_ABOVE_CEILING`, §2.6), never silently cut. With `riskUsd`, the size
the risk gives is capped by the ceiling and the cut is reported (`warnings: ["QTY_CAPPED_TO_CEILING"]`, `cappedFrom`), as D-017 does.
**Open probe (§4.1):** if the trader's own tools place a stop on an entry, a bridge-placed stop would be a second one. The tool
always places the explicit stop it was given; whether that duplicates something is the probe's question, not a gate.
No `manage` block in this tool: "cover one at 1:1" and "if X, take profits" are manage plans (§4.2) or the immediate tools.

**`scale_in_position`.** Gate §2.1 then: position exists and matches `expectedPosition`; exactly one working protective stop
whose price equals `expectedStopPrice` (else `STOP_MISSING`/`STOP_AMBIGUOUS`/`STOP_CHANGED`); `side` of the add = the
position's side; ceiling on `position + qty`; an armed management plan of the bridge on this position → `MANAGER_BUSY` (§below).
Then `ManageAdd` (market) and
**after the fill** `ManageResizeStop` to the full position qty at the stop's own price (a partial fill counts; D-056 rule 2). If the
stop cannot grow, the added contracts are closed at market and the result is `rejected` with
`warnings: ["ADD_CLOSED_STOP_NOT_GROWN"]`. The stop is the caller's explicit stop (R5): the one it just read, named by
`expectedStopPrice`; the bridge supplies none. With no working stop the call is refused (`STOP_MISSING`): place one first with
`move_stop` + `createIfMissing`.

**`scale_out_position`.** Position matches; `qty < position qty`; `MANAGER_BUSY` as above. Order of
steps: resize the stop to the remaining qty first, then exit at market, and restore the stop qty if the exit fails (the §9.4
sequence, `ExitStep.Resizing → Exiting → Restoring`, moved into `DirectTrade.cs` so the primitives are shared, not copied).
`completed` when the exit filled and the stop covers exactly the remainder. The protective stop is resized whoever placed it
(a strategy's, an ATM's, a manual one; an ATM stop's reaction is a probe, §4.1).

**`close_position`.** `qty` omitted or equal to the position: per-instrument `CancelAllOrders` + `Flatten` (NinjaTrader's own
close; the same call `CloseAccount` already makes) with every cancelled order listed in `cancelledOrders`, whoever placed it
(a strategy's orders included: this is what NinjaTrader's own Flatten does). `qty` less than the
position: exactly `scale_out_position`'s steps. A short and a long are closed by the opposite order; never reverses.
`NO_POSITION` (409) when flat.

**`flatten_account`.** Everything on the account (or the named instruments): working orders cancelled, positions closed,
**and armed/held plans of that account disarmed** (reason `DISARMED_BY_FLATTEN`), listed in `plansDisarmed`. `completed` when no
position and no working order remains. Allowed on an account whose daily loss is blocked.

**`cancel_order`.** The order must exist on the named account (`ORDER_NOT_FOUND` 404, `ACCOUNT_MISMATCH` 409); if it is
already terminal → `ORDER_NOT_WORKING` (409, `details.state`), never "completed" for something this call did not do;
`expectName` mismatch → `ORDER_NOT_FOUND`. The stop of a **triggered** plan or of an armed management plan → `MANAGER_BUSY`;
any other order, whoever placed it, is cancelled, with `warnings: ["UNPROTECTED"]` when it was the last protective stop of an
open position. Cancelling a stop is risk-increasing by effect, so it is treated as
risk-increasing for gate rows 7–8 **only when it leaves an open position without a protective stop**; otherwise it is reducing.

**`move_stop`.** Resolves the one working protective stop of the position (or `orderId`). Computes the new price (`to.price`, or
average price ± `offsetTicks` for breakeven). Direction: moves toward price = *tighten*, away = *loosen*. **A loosen is refused with
`WOULD_LOOSEN_STOP` unless the call carries `allowLoosen: true`** (the agent sets it only when the owner's words say loosen, widen,
give it room): this is the no-prompt safety net for a misheard price, and the flag appears in the read-back. A loosening call is
risk-increasing (gate rows 7–8: Plans on, daily-loss room; and the new risk is checked against the daily-loss room). Side and
distance as T9 (`STOP_WRONG_SIDE` when the new stop would trigger at once, `STOP_TOO_CLOSE` inside `minStopDistanceTicks`).
`expectedStopPrice` must equal the live stop (`STOP_CHANGED` else) unless `createIfMissing`. With no stop and `createIfMissing:
true` the bridge places one `StopMarket` for the **whole** position quantity (`ManagePlaceStop`; the price is the caller's).
Result: `before.stopPrice`, `after.stopPrice`, `direction: "tighten" | "loosen" | "same" | "created"`,
`warnings: ["STOP_LOOSENED"]`. `MANAGER_BUSY` when an armed management plan of the bridge manages that stop.

**`MANAGER_BUSY` (the one ownership rule left, and only about the bridge's own plans).** A management plan armed through the bridge
(`arm_plan`) moves stops itself and holds `ORDERS_CHANGED` if another party moves them (PLANS §9.3 M2); the bridge's own T4/A11
rules already allow one manager per account + instrument. So a direct stop-touching call on a position with an armed management plan
is refused with `409 MANAGER_BUSY` (details: the planId): the agent disarms that plan (on his instruction) first. This is not a gate
on strategies or on anything the bridge did not arm. See Q7.

### 2.5 Stop policy (R5)

`StopSpec` is **required** on `enter_position`; there is no default in the bridge and no fallback:

```ts
const StopSpec = z.discriminatedUnion("type", [
  z.object({ type: z.literal("price"),    price: z.number().positive() }).strict(),             // a number the owner named
  z.object({ type: z.literal("ticks"),    ticks: z.number().int().min(1).max(10000) }).strict(),// distance from the last price at fire
  z.object({ type: z.literal("usd"),      usd: z.number().positive().max(100000) }).strict(),   // whole-position loss at the stop; C# turns it into a distance in ticks when the plan is built (TradeSettings.DefaultStopDistancePoints: floor to a tick, min 1 tick)
  z.object({ type: z.literal("rule"),     rule: StopRule }).strict(),                           // the plan StopRule: bar_extreme / extreme_of_run on the host chart ("under the pullback")
]);
```

- The number in `usd` is **always a call argument**: the agent supplies the owner's named stop, or his per-trade default
  (agent-side knowledge, `<default-usd>`), only when none was named. The bridge
  has no "agent default stop" setting. `TradeSettings.DefaultStopUsd` (the Ultra default, D-061) is **never** read for these
  tools; the new tools' descriptions say "Ultra only" about it.
- `rule` keeps "levels come from the chart, never from arithmetic": the indicator/bar logic is evaluated in C# at fire time.
- Every other entry-class operation names its stop too: `scale_in_position` by `expectedStopPrice`; `move_stop` by the new price.
- `draft_plan`'s description tells the agent to use `trade.defaultStopUsd` for an enter-now plan with no stop (verified in
  `plans.ts`). That sentence must be scoped "Ultra only" (doc change, §9.5).

### 2.6 The ceiling (R6)

- **What it caps.** After every risk-increasing execution operation: (a) any single order ≤ ceiling; (b) the **absolute net position**
  of that account + instrument ≤ ceiling. `enter_position`: `qty ≤ ceiling`. `scale_in_position`: `position + qty ≤ ceiling`.
  Plans keep their existing behaviour (S11 warning, trigger-time reduction with `cappedFrom`, D-017/D-056). `null` = no ceiling
  (D-061), then only `qty ≤ 1000` applies. Per-account ceilings: not proposed.
- **How an over-ceiling request is reported.** For the direct tools and `enter_position` the call is **refused**, nothing sent:
  `422 QTY_ABOVE_CEILING`, `details: { requested, position, ceiling, allowed }`, message "The contract ceiling is 10 and this would
  make 12. Nothing was sent. Only you change the ceiling, in the bridge window (Settings)." Reason for not cutting silently: with no
  confirmation prompts a smaller size than asked would be invisible. A risk-sized plan keeps the D-017 reduction because the owner
  accepted it there.
- **Where he sets it.** Settings tab of the bridge window (`TradeSettingsPane`): a field "Contract ceiling" (empty = none; 1–50 to
  start; the range is the owner's to widen). Stored in `trade-settings.json` (`maxQtyCeiling`), applied **at once** (no reload,
  no disarmed plans), shown in `bridge_status.config.maxQtyCeiling` (unchanged wire, `null` = none). `bridge.config.json`'s
  `maxQtyCeiling` becomes the first-run seed only. Today's reload requirement (§1.4) is the main reason.
- **Is `propose_setting_change` the right path? No.** It queues NinjaTrader options for offline apply and is built on an
  allow-list of `Config.xml`/`UI.xml` elements; the ceiling is a bridge setting changed instantly in the window by the owner. Putting
  it on that path would also invite the agent to propose changing its own limit. The agent never changes the ceiling and never
  suggests editing a file; it reports the ceiling when a request is refused. A test pins that no allow-list entry or tool can write a
  bridge setting (§7).

### 2.7 Kaze lines and descriptions

Kaze lines are in the table. Each needs the pair in `shared/vectors/avatar/tool-phrases.json` and `AvatarPhrases.cs`
(T-138) and a row in TOOLS.md. Proposed **Desc** texts (word for word in TOOLS.md and code; drafts for WP-B0b):

- `arm_plan`: "Arm a draft plan when the trader tells you to (e.g. 'arm it', 'approve p_0052'). Send the planId, revision and hash from draft_plan and a new requestId. The bridge runs the same checks as the trader's Approve click. A changed revision is refused. Say 'armed' only when the answer says so; nothing is filled yet. Never arm on your own idea."
- `reject_draft`: "Reject a draft plan when the trader says so (e.g. 'reject that one'). The draft ends as cancelled and is archived. To stop an ARMED plan use disarm_plan; to remove a draft without a record use discard_draft."
- `enter_position`: "Open a position now, on the trader's explicit instruction. You must send the stop (a price he named, ticks, a dollar amount or a plan stop rule) and the size (a quantity, or a dollar risk only when he asked for risk sizing). If the trader names no size, send qty = bridge_status trade.defaultQty. If he names no stop, send his default stop from your instructions. Never ask for either. One new requestId per instruction. The answer is a state: accepted and pending mean sent, not filled; completed means filled with the stop working. Report the state in the trader's words."
- `scale_in_position`, `scale_out_position`, `close_position`, `flatten_account`, `cancel_order`, `move_stop`: same pattern (instruction required, `requestId`, `expectedPosition` from get_positions, state vocabulary, "never on your own idea"; `move_stop` explains `allowLoosen`).
- `get_action_result`: "Read what happened to an earlier execution call, by its requestId. Use it after a timeout, a pending or unknown answer, or before reporting. Then read positions and orders to confirm."
- `send_notice`: "Show the trader one short plain-text note in Kaze's bubble. Silent: no sound, no pop-up. At most 48 characters, no ids, no tool names, no underscores. Not for orders or questions."

### 2.8 New error codes (API.md §4 and `ErrorCode.All` in the same change)

| HTTP | Code | Retryable | Meaning |
|---|---|---|---|
| 403 | `SCOPE_FORBIDDEN` | no | The key used (observer scope, §5.4) may not call this route. |
| 404 | `REQUEST_NOT_FOUND`, `ORDER_NOT_FOUND` | no | Unknown requestId / orderId. |
| 409 | `REQUEST_ID_REUSED` | no | Same requestId, different body. |
| 409 | `ORDERS_DRY` | no | Controls → Plan orders is on DRY RUN. |
| 409 | `PLANS_OFF`, `DAILY_LOSS_LIMIT`, `POSITION_MISMATCH`, `REVISION_MISMATCH` | no | (exist as plan codes) now also HTTP errors on the new routes. `DAILY_LOSS_LIMIT` only when the owner has the guard on for that account. |
| 409 | `MANAGER_BUSY` | no | An armed management plan of the bridge manages that position or stop (§2.4). `details.planId`. |
| 409 | `ACCOUNT_NOT_CONNECTED`, `ACCOUNT_MISMATCH`, `NO_POSITION`, `ORDER_NOT_WORKING` | no | |
| 409 | `STOP_MISSING`, `STOP_AMBIGUOUS`, `STOP_CHANGED`, `STOP_WRONG_SIDE`, `STOP_TOO_CLOSE`, `WOULD_LOOSEN_STOP` | no | (the first four, and `STOP_*`, exist as plan codes) |
| 422 | `QTY_ABOVE_CEILING` | no | §2.6. |

Plan reasons added: `REJECTED_BY_AGENT`, `DISARMED_BY_FLATTEN`; `armedBy: "agent"`. MCP-side: `OUTCOME_UNKNOWN`. **Retired:** `LIVE_DISABLED` (plan code S10/A5/T3) and the codes of the first draft of this spec `ACCOUNT_KIND_UNKNOWN`, `STOP_MANAGED_ELSEWHERE`, `SCOPE_FORBIDDEN` stays only if the scoped key (Q1) is built.

---

## 3. One behavior on every account: what the owner controls now

### 3.1 What is removed (supersedes the first draft's live switch, `MayTrade`, unknown kind, sync detection)

| Removed | Where it is today (verified, §1.2) |
|---|---|
| The per-account live switch (Controls pill, `LiveAccounts`, `closeAtLimit`, `MayTrade`, `MayBackstop`) | never built; was only in the first draft |
| `OrderGateway.Guard` and `LiveRefusedException` (refuse every non-Sim account) | `OrderGateway.cs`, under `Send`, `Resize`, `MoveStop`, `Kill`, `CloseAccount` |
| The other order-path `IsSimAccount` checks | `OrderGateway.Start`, `ManageRunner.cs:110` and `:224`, `DailyLossWatch.cs:137` and `:148` |
| Plan checks S10, A5, T3 and the code `LIVE_DISABLED`; `BridgeConfig.AllowLive` | `LiveChecks.cs:50`, `ArmChecks.cs:59`, `TriggerChecks.cs:210`, `BridgeConfig.cs` |
| The "unknown" account kind, `kindKnown`, `ACCOUNT_KIND_UNKNOWN` | never built |
| Ownership detection, `owner`/`stopOwners`, the owner-listed external managers, `STOP_MANAGED_ELSEWHERE`, the `external` stop type | never built (§4) |

What stays as plain information: `AccountsHandler.Kind` (`sim`|`live`) is still reported on `list_accounts` for the owner's and the
agent's reading, and drives only the two **cosmetic** sites: the Kaze fill slash (`EventSources.cs:175`, D-049) and the card label
(`PlanCards.cs:406`). **No decision depends on it.**

### 3.2 What `OrderGateway` becomes

- Every primitive acts on whatever `Account` object NinjaTrader gives it: Sim, Playback, a broker account, an evaluation account, any
  provider. The only refusal left in `OrderGateway` is a null account or instrument. `Faults()` is honoured on any account (§2.1).
- `core`: `LiveChecks` S10, `ArmChecks` A5, `TriggerChecks` T3 are deleted; `IPlanWorld.AccountKind` stays only if another caller
  needs it (S3 "account exists" does not). `BridgeConfig` keeps parsing the key `allowLive` (so an existing file does not become
  "corrupt") and ignores it, with one startup line "allowLive is no longer used". Wire: `config.allowLive` stays in `GET
  /v1/status` as a **deprecated constant `true`** for compatibility (documented; removal is an API 2.0 matter).
- `design/DECISIONS.md` D-020 ("live is the goal; plans are Sim-only while building") and D-050 ("Sim and Playback only") are amended
  by the new decision of §8: there is no live gate in the software.
- Reason: the owner (2026-10-03): the software operates identically on every account; whether an account is "real" is not the
  software's business; he tests on Sim first by his own choice and then does the same on live; he is the last guard.

### 3.3 What the owner controls now

All in the bridge window, all window-only (no route, no tool changes them; the agent can read them in `bridge_status` and
`list_accounts`, and may only switch things **off** where D-039/D-040 already allow it: `pause_agent`, `disarm_all_plans`), all
**persisted** (§3.5):

| Control | Where | Effect |
|---|---|---|
| **Agent switch** | Controls tab (D-039) | off: every route but status and the "off" routes answers `423 AGENT_PAUSED`; turns Plans off with it |
| **Plans switch** | Controls tab (D-039) | off: armed/held plans disarmed, arming and every risk-increasing execution tool refused `PLANS_OFF` |
| **Plan orders** and **Trade management**: DRY RUN / ON | Controls tab (D-050, existing) | dry: nothing is sent (`ORDERS_DRY`, or `DRY_RUN_WOULD_ENTER` for plans). The wire values stay `dry` / `sim`; the window label becomes "On" because it is no longer Sim-only (B3 detail) |
| **Contract ceiling** | Settings tab (§2.6) | caps orders and the net position; applied at once |
| **Daily-loss guard**: on/off and limit, per account | Settings tab (§3.4) | see below |

There is no other switch. In particular there is no live switch and no kind-based permission.

### 3.4 The daily-loss guard toggle (R9)

- **What it is.** A per-account setting, persisted, edited only in the window (Settings tab, "Daily loss"): a **limit** (USD, as today)
  and an **on/off** toggle. The Risk rows move from the Controls tab to the Settings tab, next to the ceiling.
- **Off:** the guard does nothing for that account: no tracking, no block, no closing, no disarming of plans, no alerts, no refusal
  from the room check (`CanRisk` returns true even if the stored limit is invalid); `trading needs no limit`. Turning it off while the
  account is blocked **lifts the block at once** (the owner's own act; D-041's "not lifted before the next session" applies to a
  limit raised while on).
- **On:** exactly today's D-041 behavior (needs a limit amount; blocks entries; at the limit disarms plans, alerts once, closes every
  position and cancels every working order, and keeps closing a position that appears while blocked), **applied identically to every
  account kind**, with the existing rule that unreadable P&L blocks entries and closes nothing. The toggle cannot be turned on without
  an amount (the window says "enter a limit first").
- **Where it lives.** `risk.json`, new key `dailyLossGuard: { "<account>": true|false }` next to `dailyLossLimitUsd`
  (`RiskSettings`; `Check`/`Set` keep their validation; the limit value is kept when the toggle is off, so flipping back needs no
  retyping). `DailyLossGuard` takes an `enabledFor(account)` function like its `limitFor` one. **Downgrade note:** a bridge built
  before this change rejects the new key (strict parse) and loads no limits (with its warning), so the file must not be shared
  with an older build.
- **Default and migration (proposed; Q5).** No stored record for an account → **off** (no limit exists; same as today where an account
  with no limit has no guard). An account that already has a limit in an existing `risk.json` (no `dailyLossGuard` key yet) → **on**
  (today's behavior is preserved; nothing changes silently for an account he already configured). Saving a limit for an account with
  no record sets it on. The window shows the state per account.
- **Shown to the agent.** `GET /v1/status` `dailyLoss[]` (today: only accounts with a limit) gains `guard: "on" | "off"` per entry and
  lists every account that has a limit, on or off; an account without any record is absent (guard off). `list_accounts` is
  unchanged. A tool-level change is not needed: the agent reads `bridge_status`.
- **Interaction with the gate (§2.1 row 8):** row 8 runs only when the guard is on for that account.

### 3.5 Restart: what survives and what does not (R10)

Settings are the owner's and nothing resets his permission. After a NinjaTrader or bridge restart the agent re-reads positions,
orders and plans (the first call after the restart finds a new `session.json` token; the MCP client re-reads it once, existing
behavior) and continues.

| Survives a restart (persisted files) | Does not survive |
|---|---|
| Agent, Plans, Plan orders and Trade management switches (`switches.json`, D-039); the ceiling and the other trade settings (`trade-settings.json`); daily-loss limits and toggles (`risk.json`); drafts, ended plans and their history (`plans.json`); the request ledger (`actions.json`); alerts (`alerts.json`); drawings | **Armed and held plans**: disarmed `BRIDGE_RESTARTED` (verified, `PlansHandler` startup); a **triggered** plan fails `INTERRUPTED` ("check your position"). A recompile or a chart reload disarms armed plans too (NinjaTrader limit, `PENDING-TESTS.md`; a host-chart reload alone holds or cancels them, PLANS §4.1); the agent says so |
| Positions and working orders (NinjaTrader's own; stops stay where they are) | In-flight execution calls: their ledger rows become `unknown BRIDGE_RESTARTED` (§2.1) |
| | Event cursors (`gap: true`), chart ids (`list_charts` again), the Kaze notice queue |

A standing conditional exit (§4.2) is a manage plan, so a restart disarms it. Whether the agent re-arms it on its own is Q8.

---

## 4. Strategies, and standing conditional instructions

### 4.1 Strategies are manual buttons: no ownership gating (R4 rev 2)

The owner's sync strategy is only a set of buttons (breakeven, move stop, trail, measure); every action is manual and his decision.
It is not a bot. So **the bridge does not detect, label or refuse anything because of who placed an order or runs a strategy**: no
`owner` field, no external-manager list, no `STOP_MANAGED_ELSEWHERE`, no strategy list on `get_chart`. The agent may manage, close,
flatten or change the stop of any position under any strategy, on his instruction. The only remaining refusal that mentions managers is
`MANAGER_BUSY` (§2.4), and it concerns **the bridge's own armed management plans** only.

**Two-manager risk, stated plainly and not blocked.** If the agent moves a stop and a human or a tool moves it too, two parties act on
one stop; the last write wins. The bridge's tools return the live values (`before`/`after`, `expectedStopPrice` checks) so the agent
reports what actually happened, and `expectedPosition`/`expectedStopPrice` make a stale instruction fail rather than act on old
state. That is the whole mitigation; nothing more is built.

**Probes to run on Playback (unverified, nothing is built for them):**
- **P-sync-1 (the one that matters):** with the sync strategy on and the owner entering with no stop ("go long"), **who places the
  stop**: the strategy, the owner, or nobody? If the strategy places it, a bridge-placed stop from `enter_position` would be a second
  stop and the agent must not duplicate it. Record the working orders and their names right after the fill. If it does, the open
  design question (a "no stop from the bridge" entry type, against R11's explicit-stop rule) goes to the owner then; it is not
  specified now.
- P-sync-2: does the strategy keep or re-place a stop after a partial exit or a flatten.
- P-sync-3: do ATM stops resize themselves on a partial close (PLANS §9.5 already infers the plan overrides them).

### 4.2 Standing conditional instructions (R12): "if X happens, do Y"

**Specification: a management plan (`intent: "manage"`) armed with `arm_plan` on his instruction.** The agent drafts it with
`draft_plan` (read-back as today), then `arm_plan`. What the plan engine supports **today** (verified in PLANS.md §9 and
`mcp-server/src/schemas/plan.ts`; the engine code itself was not re-read):

| Instruction | Form that exists today |
|---|---|
| "if price reaches the VWAP, take the profits" | rule `exit_all` (whole position at market) or `scale_out {qty\|fraction}` with `after: { touch: "at_or_above" \| "at_or_below", level: { indicator, plot } }` (D-051: an indicator plot of the host chart, read on the bar; also a number or a drawing). `at_or_above` for a long, `at_or_below` for a short |
| "exit at 16:00", "breakeven at 1R", "trail after 2R", "cover half at 2R" | the existing rules and `{ r: n }` levels (PLANS §9.2) |
| Lifetime | none by default: the plan works until the position is flat (`completed`), at most 7 days; `expiresAt` optional |

**Behavior to state honestly (all inferred from the design, unverified in a run):** the condition is judged **on a closed bar of the
host chart** (`touch` = the bar's high/low reached the level), and the exit is a **market order at that bar's close**, not at the
touch and not a resting limit. On the 30-second chart that is up to 30 s late.

**Gaps (the plan engine cannot do these today):**
1. **Percent pullback** ("if it pulls back 10%, take it out"): no primitive. `{ r: n }` is a multiple of the initial risk, not a percent
   of a move or of the open profit, and nothing in the documented engine state tracks the best price since entry. What "10%" measures
   (of price, or of the open profit, or of the move) is itself undefined. Needs a new condition (e.g. `retrace`) and best-price
   tracking in the engine state: new C# in `core` (`ManageEngine`), a package of its own (B6, optional, §9.3). Until then the agent
   says it cannot, and offers an `{ r }` or a level it can read from the chart. Q6.
2. **Tick-level trigger**: none. A tick-fast "if price touches X" is a price **alert** (tick feed) which only notifies, never acts. A
   plan acts on bar closes. The agent must say which one it set up.
3. **Needs an open position with a protective stop at Arm** (A8/A9; `NO_STOP` unless `protectiveStop` is given): "if X, take profits"
   cannot be armed before the entry exists. (An entry plan's own `manage` block, D-056, carries rules from the start but
   `enter_position` does not expose it; the agent arms a manage plan right after the fill.)
4. **One armed management plan per account + instrument** (A11) and an armed plan is immutable: adding or changing a conditional exit
   means disarm, redraft with the union of rules (up to 6), arm again.
5. **A held plan.** Any change of the position quantity or of the stop by another party (including the agent's own `scale_in_position`
   or `move_stop`, which are refused with `MANAGER_BUSY` while the plan is armed, but also a hand edit) makes the plan `held`
   (`POSITION_CHANGED`/`ORDERS_CHANGED`) until Continue, which is window-only today. This spec lets `arm_plan` on a `held` plan do
   the Continue (same checks), on his instruction (§2.2).
6. The **Trade management** switch must be ON (not dry) for the plan to act; in dry mode it only logs "WOULD MOVE STOP/EXIT".
7. How `exit_all` closes (Flatten for that instrument, or an exit order plus cancels) is an open T-088 drill in PLANS §9.2.

Observation Mode stays advice-only: the observer profile has no `arm_plan` and cannot create a standing exit (§5).

---

## 5. Observation Mode: the observer profile and the notice tool

### 5.1 Profiles

`mcp-server/src/index.ts` reads `NT8_MCP_PROFILE` (`standard` default | `trader` | `observer`) or `--profile`. `createServer`
takes a `profile` option, registers only that profile's tools and names the server `nt8` (standard/trader) or `nt8-observer`
(so the main session's deny rules and the observer's permissions address different servers: `mcp__nt8__…` vs
`mcp__nt8-observer__…`). The client sends `X-NT8Bridge-Profile: <profile>` (labelling only, never trusted) so the Activity log
can tag lines.

| Profile | Tools |
|---|---|
| `standard` | today's 40 + `get_action_result` + `send_notice` (the default; no execution tool) |
| `trader` | `standard` + the nine execution tools |
| `observer` | **only** the explicit allow-list below |

### 5.2 Observer allow-list (positive, in code and in a test)

`bridge_status, list_charts, get_chart, get_bars, get_indicator_values, screenshot_chart, get_instrument, list_accounts,
get_positions, get_orders, get_open_risk, get_events, list_drawings, list_chart_templates, list_platform_settings,
list_setting_proposals, list_plan_adapters, check_plan, list_plans, get_plan, list_alerts, get_action_result` (reads);
`draft_plan` (**observer variant**), `discard_draft`; `create_price_alert, create_condition_alert, remove_alert`; `send_notice`.

Everything else is excluded **by default**, and a test asserts `observerTools ⊆ OBSERVER_ALLOWED` so a future tool is excluded
until someone adds it on purpose. Excluded on purpose: all nine execution tools, `disarm_plan`, `disarm_all_plans`,
`pause_agent`, `ultra_off` (R1: the observer calls none of the disarm/reject/cancel/close operations), `propose_setting_change`,
drawing tools, chart-control tools.

Holes closed:
- **`draft_plan` observer variant has no `ultra` field** (strict schema, so `ultra:true` is rejected as unknown). Without that, a
  draft with Ultra on would arm. It has its own **Desc** row in TOOLS.md and the description test is keyed by (profile, tool).
- **Drafts are not silent.** A draft raises the D-056 pop-up and Kaze's "New plan" bubble (Controls toggles exist). Observer
  drafts therefore do the same unless the toggles are off. A bridge-side "quiet draft" for observer-scoped requests is possible
  only with a scoped key (§5.4); it is not specified here and the plan keeps observer proposals agent-side by default.
- The observer reads events with `get_events` (`types` includes the new `action.changed`).

### 5.3 The notice tool `send_notice` (WP-B5)

- **Route** `POST /v1/notices` body `{ "text": "..." }` → `{ "shown": true|false, "surfaces": ["window","float"], "expiresInMs": 8000 }`.
  Read-class in every other respect: no order, no plan, no state change. Registered in `standard`, `trader` and `observer`.
- **Rules (same code in TS and C#, shared vector `shared/vectors/notices/rules.json` of accept/reject cases):**
  **exactly the Kaze line rules of T-138**: 1–48 characters, `^[A-Z].*\.$` (starts with a capital letter, ends with a full stop), no
  underscores, braces or other symbols (letters, digits, space and `, : ; ' - / % + ( )` only), no id-like token
  (`\b[a-z]_\d+\b`), no registered tool name, no run of capitals (`\b[A-Z]{2,}\b`, so no acronyms), none of the words
  `api json http https url mcp route routes endpoint payload schema tool tools id ids`. **Stated plainly: as written this blocks
  the owner's own level notices ("Price reached VWAP.", EMA, PP).** They must be spelled out ("Price reached the average price.").
  **Open question Q2** asks whether to relax the acronym rule for notices only; until he answers, the rule is the Kaze rule.
- **Display (the plan-bubble path, not the tool-line path).** `AvatarCalls.Classify` returns `None` for `POST /v1/notices`
  (like the events long-poll), so the call itself does not move Kaze to Working/Done and its text is not replaced by the generic
  tool line. `AvatarFeed.Notice(text)` queues the text (newest wins after a 3 s minimum, queue of 3, identical text within 60 s
  is dropped, at most 6 per minute then `422 LIMIT_EXCEEDED` with `details.retryAfterMs`). While a notice is active it is the
  `Say` line of the window header and the Kaze float's bubble for **8 s** (a bubble that does not open the plan pop-up, quiet
  amber border), through `ScreenPrivacy.Show` like every Say. **Silent: no sound, no NinjaTrader Alerts entry, no pop-up window.**
  Higher-priority moments (Worried, Fill, Refused) still own the line. The bubble can be switched off (`KazeFloat` "Speech
  bubble"), so every notice is also written to the Activity tab (`BRIDGE`, "Note from the agent: …"); `shown: false` with
  `surfaces: []` means "logged in Activity only".
- **Agent off → `423`** like every route. Kaze lines for the tool itself (needed by CI, shown only if the classification ever changes)
  are in the table in §2.2.

### 5.4 Technical separation of the observer (what is and is not enforced)

1. **Registration (TS):** the observer server never registers an execution tool (§5.2, tested).
2. **Client permissions** (the agent client's own settings): deny every `mcp__nt8__*` tool for the observer session and allow only `mcp__nt8-observer__*`;
   the observer never reads `session.json`.
3. **Scoped key (C#, recommended, Q1):** `session.json` gains an `observerToken`; the MCP server in the observer profile reads
   only that. The bridge maps token → scope; the observer scope may call `GET` routes, plan draft/replace/delete/check, alert
   routes, `POST /v1/notices` and `GET /v1/trade/results/*`; everything else answers `403 SCOPE_FORBIDDEN`, and `?ultra=1`
   is refused for it. **Limit, stated plainly:** any process running as the same Windows user can read `session.json` and use
   the full token (API.md §2.4); this layer protects against a profile bug or a client that was only handed the observer key, not
   against a process that reads the file. Nothing in layers 1–3 stops a determined local process; the owner's real boundary is the
   Agent, Plans and Orders switches, the ceiling and the daily-loss toggle.

---

## 6. The fake bridge world (WP-B1)

### 6.1 `--world <path>` and `FakeBridgeOptions.world`

`npm run fake-bridge -- --world shared/vectors/world/default.json [--port N]`; tests pass a parsed object. No `--world` = today's
goldens (nothing existing changes). A zod schema in `mcp-server/src/fake/world.ts` (strict: an unknown key is an error naming it).

```jsonc
{
  "schema": "nt8bridge.fake-world/1",
  "clock": { "now": "2026-01-05T09:30:00.000-05:00", "fixed": true },          // optional; fixed = does not advance
  "instruments": [ { "fullName": "MNQ 12-26", "masterName": "MNQ", "tickSize": 0.25, "pointValue": 2, "lastPrice": 20000.0 } ],
  "charts": [ {
      "chartId": "c1", "instrument": "MNQ 12-26", "period": { "type": "Second", "value": 30 }, "helper": "ready",
      "indicators": [ { "name": "SampleBand", "displayName": "SampleBand()", "panel": 1, "visible": true,
          "parameters": [ { "name": "Period", "type": "int", "value": 21, "editable": true } ],
          "plots": [ { "name": "Upper", "values": [ 20010.0 ] }, { "name": "Lower", "values": [ 19990.0 ] } ] } ],
      "bars": { "generate": { "count": 300, "startPrice": 20000.0, "step": 0.25, "pattern": "flat" } }   // or an explicit rows array
  } ],
  "accounts": [
    { "name": "Sim101",    "kind": "sim",  "connection": "Simulated Data Feed", "connected": true, "currency": "USD", "cashValue": 50000, "realizedPnl": 0, "unrealizedPnl": 0 },
    { "name": "LIVE-TEST", "kind": "live", "connection": "Test Broker Feed",    "connected": true, "currency": "USD", "cashValue": 50000 }   // same behavior as Sim101; kind is information only
  ],
  "positions": [ { "account": "Sim101", "instrument": "MNQ 12-26", "side": "long", "qty": 2, "avgPrice": 20000.0 } ],
  "orders":    [ { "account": "Sim101", "instrument": "MNQ 12-26", "name": "ForeignStop", "action": "Sell", "type": "StopMarket",    // any name: treated like every other order
                   "qty": 2, "filled": 0, "stopPrice": 19950.0, "state": "Working" } ],
  "settings": {
    "maxQtyCeiling": 10,                                   // null = none
    "switches": { "agent": true, "plans": true, "orders": "sim", "manage": "sim" },
    "dailyLoss": [ { "account": "Sim101", "limitUsd": 500, "guard": true, "lossUsd": 0 } ],   // guard false = the guard does nothing; omitted account = off
    "minStopDistanceTicks": 4
  },
  "faults": { "rejectEntry": false, "rejectStop": false, "rejectChange": false, "rejectExit": false, "delayStopAckMs": 0,
              "dropResponseAfterExecute": [ "POST /v1/trade/close" ],       // execute, then close the socket without answering (once per entry)
              "restartBetween": false },                                    // mark rows unknown BRIDGE_RESTARTED on demand
  "events": [ ]
}
```

- There is **no live-switch state** in the world and no route or test hook for one: the fake behaves the same for `Sim101` and `LIVE-TEST`.
  `kind` is served on the wire as information.
- Numbers in worlds are synthetic. **Public-safe (Rule 1) test:** every file under `shared/vectors/world/` is scanned: account
  names must match `^(Sim\d{3}|Playback\d{3}|LIVE-TEST|[A-Z]+-TEST)$`; no vendor, firm, user-path or Notion strings.
- A world's `faults` apply to every account (mirrors the C# rule, §2.1).

### 6.2 Fake behaviour

A mutable `FakeBook` (positions, orders, plans' engine hooks) behind the existing read routes. Deterministic fill model: a
market order fills at `lastPrice` after `fillDelayMs` (default 0), optional `partialFirst: n`. Events emitted exactly as the real
bridge would: `order.changed`, `execution`, `position.changed`, `plan.changed`, and the new `action.changed`. Order names follow
the engine (`AB:<planId>:E/S/X`, direct actions `AB:<actionId>:X/S`). The fake implements the **same gate order** (§2.1) through
shared decision vectors (§6.4), the ledger (`requestId` dedupe, `REQUEST_ID_REUSED`, restart → unknown), the ceiling, the
daily-loss room (only for accounts whose `guard` is true), the Orders/Plans switches and the agent switch (423 on every
new route; none is in `ANSWER_WHILE_PAUSED`).

### 6.3 Fake routes (one per new operation)

| Route | Fake behaviour |
|---|---|
| `POST /v1/plans/{planId}/arm` | `FakePlans` state change draft → armed after the A-checks it implements (revision/hash, live, Plans, daily loss); `armedBy: "agent"`; for `{now:true}` plans triggers the fill model |
| `POST /v1/plans/{planId}/reject` | draft → cancelled `REJECTED_BY_AGENT` |
| `POST /v1/trade/enter` | builds the plan, arms it, fills at last price, places `AB:<plan>:S` sized to the fill |
| `POST /v1/trade/scale-in` / `scale-out` / `close` / `flatten` / `cancel-order` / `move-stop` | mutate the book as the real primitives would, including stop resize order, restore on failure, `cancelledOrders`, `plansDisarmed` |
| `GET /v1/trade/results/{requestId}` | ledger lookup |
| `POST /v1/notices` | rules from the shared vector; stores the last notices for assertions; limits |
| `GET /v1/accounts`, `/v1/positions`, `/v1/orders`, `/v1/risk`, `/v1/status` | served from the book/world; `/v1/status` `dailyLoss[]` gains `guard` |

### 6.4 Shared decision vectors

`shared/vectors/trade/gate.json`: a table of `{ case, op, accountKind, ordersSwitch, plansSwitch, agentOn, dailyLossGuard, dailyLossBlocked,
ceiling, position, armedManagePlan, request → expectedCode | "allow" }` (`accountKind` is a column to prove it changes nothing). C# `TradeGateTests` and the fake's gate both run it, so the
two cannot drift (the pattern already used for alerts and Kaze phrases).

---

## 7. Tests

### 7.1 Tests to amend, by explicit list (R8)

| File | Change |
|---|---|
| `mcp-server/test/unit/forbidden-tools.test.ts` | Keep `FORBIDDEN` and the `/order/` check. Add `EXECUTION_TOOLS`, the nine execution tools **by name**: `arm_plan`, `reject_draft`, `enter_position`, `scale_in_position`, `scale_out_position`, `close_position`, `flatten_account`, `cancel_order`, `move_stop`. Four of them trip the rules (`arm_plan`, `close_position`, `flatten_account`, `cancel_order`, the last also on `/order/`); the other five are listed anyway so the list is the whole truth, not a way round the regex. `get_action_result` and `send_notice` match nothing; they join the reads / `MUTATING_ALLOWED`. New tests: every tool matching `FORBIDDEN` or containing `order` is in `EXECUTION_TOOLS`; `EXECUTION_TOOLS` are registered **only** in `trader`; `standard` registers none; observer ⊆ `OBSERVER_ALLOWED`; observer `draft_plan` schema has no `ultra`. The "regex catches" sample list stays (the regex still catches them; the names are now on an explicit list). |
| `mcp-server/test/unit/tools-plans.test.ts:341` | "there is no tool that arms" → in `standard` there is none and calling `arm_plan` fails; in `trader` `arm_plan` exists; `continue` and `trigger` still do not exist. |
| `mcp-server/test/contract/phase4-drafts.test.ts:170` | Remove `arm` from the 404 verb list (it is now a route); keep `continue`, `trigger`, `resume`; the PATCH-state check stays. Arm and reject are covered by a new `phase5-trade.test.ts`. |
| `core/src/Http/Routes.cs` and `core/tests/Http/RouteGuardTests.cs` | `Routes.All` gains the 11 routes (40 → 51); new `Routes.MoneyRouteExceptions` beside `ReadExceptions`, listing exactly the routes whose segments start with a forbidden word: `POST /v1/plans/{planId}/arm`, `POST /v1/trade/close`, `POST /v1/trade/flatten`, `POST /v1/trade/cancel-order`; `ForbiddenStarts` is unchanged (it still catches `trigger`, `execute`, `submit`, `order`, `position`, `resume`, `enable`, …). `RoutesAllEqualsApiDoc`: count 40 → 51. `GuardCatchesAnArmRoute`: its samples (`/plans/{id}/arm`, `POST /v1/orders`, `/v1/positions/flatten`) now include one approved route, so change them to `POST /v1/plans/{id}/trigger`, `POST /v1/orders`, `POST /v1/positions/close`. `BuildRejectsAnUnapprovedHandler`: replace `POST /v1/plans/{planId}/arm` by `POST /v1/plans/{planId}/trigger`. New test: every route in the exception list is also in `Routes.All`, and nothing outside the list matches a forbidden start. |
| `core/src/Http/Routes.cs` `AnswerWhilePaused` and `fake/server.ts` `ANSWER_WHILE_PAUSED` | unchanged: none of the new routes answers while the Agent is off. A test pins that. |
| `design/API.md` §10 + §4 (WP-B0b), `ErrorCode.All`, `ErrorCodesMatchApiDoc` | new codes (§2.8). |
| `core/tests/Plans/{ArmChecksTests,LiveChecksTests,EngineTests}.cs`, `core/tests/Config/ConfigTests.cs`, `core/tests/Wire/FakeData.cs`, `shared/vectors/wire/status.json`, `mcp-server/src/fake/*` status | the live gate is deleted (§3.2): every test of S10/A5/T3/`LIVE_DISABLED` is removed or rewritten as "a live-kind account passes the same checks as Sim"; `ConfigTests` keeps "the key `allowLive` parses, is ignored, warns"; `status.json` keeps `config.allowLive` as the deprecated constant `true`. |
| `mcp-server/test/unit/annotations.test.ts` and TOOLS.md §0 table | new rows: `arm_plan` (true, false), `reject_draft` (true, true), `enter_position` (true, false), `scale_in_position` (true, false), `scale_out_position` (true, false), `close_position` (true, false), `flatten_account` (true, false), `cancel_order` (true, false), `move_stop` (true, false), `send_notice` (false, true) as (destructive, idempotent). |
| `forbidden-tools.test.ts` description test, TOOLS.md | Desc rows for the 11 tools; keyed by (profile, tool) so the observer `draft_plan` has its own. |
| `shared/vectors/avatar/tool-phrases.json`, `core/src/Avatar/AvatarPhrases.cs`, `core/tests/Avatar/AvatarPhrasesTests.cs` | 11 new pairs (§2.2). `AvatarMomentTests`: `POST /v1/notices` classifies `None`. |
| `core/tests/Control/TradeSettingsTests.cs`, `core/tests/Config/RiskSettingsTests.cs`, `core/tests/Risk/*` (daily-loss guard tests) | `maxQtyCeiling` in `trade-settings.json`; `dailyLossGuard` per account in `risk.json` (migration: an existing limit with no key = on; no record = off); the guard with `enabledFor` false does nothing. |

### 7.2 New tests

C# in `core/tests` (runnable in the cloud): `TradeGateTests` (the vector table), `RequestLedgerTests` (replay, reuse, in-flight
duplicate, not-pinned refusal, restart → unknown, pruning), `TradeCeilingTests` (position + qty, null ceiling, hot change),
`DailyLossToggleTests` (guard off: no block, no close, no refusal even with an invalid limit, lifts an existing block; guard on:
today's D-041 behavior; **the same results for a sim-kind and a live-kind account**; migration of an old `risk.json`; the new key
refused by an old parser is documented, not tested), `NoticeRulesTests` (shared vector), `NoLiveGateTests` (a source scan: `LiveRefusedException`,
`IsSimAccount` in an order path, `AllowLive` in a check, `LIVE_DISABLED` do not appear in `core/src` or the order-path AddOn files; the
cosmetic sites are on an explicit list), `OrderGrepTests` (the order grep `Submit|Cancel\(|(?<!State)Change\(|ChangeOrder|Flatten|CreateOrder`
matches `OrderGateway.cs` only; the new files avoid those tokens in their own names, e.g. `DirectTrade.CloseOut`, not `Flatten…`).
Mirrored in TS against the fake (contract + unit): the same vector table.

**Matrix: every execution operation × {Sim101 (kind sim), LIVE-TEST (kind live)}.** The two runs must be **identical field by field**
(states, codes, warnings, order names, events) except `account` and `kind`. There is no row for "live off", "live on" or "unknown":
those states do not exist.

Per operation, in addition: stale `expectedPosition` → `POSITION_MISMATCH`; ceiling over/at/under (explicit `qty` refused; `riskUsd`
cut and reported); Orders dry → `ORDERS_DRY`; Plans off → `PLANS_OFF` for the risk-increasing ones and **allowed** for
cancel/close/flatten/scale-out/tighten; Agent off → 423; duplicate `requestId` (same body) → one action and `replayed: true`; same id
different body → `REQUEST_ID_REUSED`; drop the response after executing → the MCP tool reconciles with the same id and reports the real
state; bridge restart between send and reply → `unknown BRIDGE_RESTARTED`, no second execution on replay; rejection faults
(`rejectEntry/Stop/Change/Exit`) → `rejected` with the reason on **both** accounts; partial fill → `completed`+`partial` for entry, stop
sized to the fill; a **foreign-named** working stop is moved, resized, cancelled and flattened like any other (no ownership refusal);
loosen without `allowLoosen` → `WOULD_LOOSEN_STOP`; `createIfMissing`; `enter_position` with each `StopSpec` kind and none (schema
refuses), with `qty` and with `riskUsd` (cut by the ceiling and reported; `SETUP_OVERSIZED`); both or neither of `qty`/`riskUsd` refused;
`MANAGER_BUSY` when the bridge's own management plan is armed and not otherwise; blocked daily-loss account with the guard on: entries
refused, closes allowed; with the guard off: nothing blocks; `flatten_account` disarms plans.
**Restart tests (fake `restartBetween`):** switches, ceiling, daily-loss limit and toggle, drafts and the ledger are as before; armed
plans are `disarmed BRIDGE_RESTARTED`; in-flight rows are `unknown`.
**Conditional exits (§4.2):** a manage plan with `exit_all` after `touch` of an indicator level exits at the bar close on which the high
reached it (long) and not before; held-plan Continue through `arm_plan`; the gaps (percent pullback) answer a clear "not supported".
Observer: tools list equals the allow-list; no execution tool is callable; `draft_plan` observer rejects `ultra`; with the scoped key
(if built) every money route answers `403 SCOPE_FORBIDDEN`. Notices: rules vectors in TS and C#, rate limit, dedupe, 423 when paused,
never touches the order book.
**Unchecked until NinjaTrader compiles it:** `OrderGateway`, `TradeHandler`, `DirectTrade`, the window code, the Kaze display.
`scripts/typecheck-addon.ps1` proves signatures only. Real behaviour needs the probes in §4.1 and Playback runs (WP-B4, L1).

---

## 8. Decision text outline for amending D-001 and D-050 (WP-B0b)

Headings and key sentences only; final wording is WP-B0b's. Numbers are proposals.

- **D-062 · Orders on the owner's instruction, on every account (amends D-001, D-050; Rule 3 in CLAUDE.md, KICKOFF-RESUME, README, GUIDE).**
  - "The MCP surface may place, change and cancel orders and arm plans **only when the trader's explicit instruction names the
    action**, through the nine execution tools, which exist only in the `trader` profile."
  - "**Orders are allowed on every account, Sim, Playback, live or any kind NinjaTrader reports, with no live gate.** Nothing in the
    software depends on account kind."
  - "Never on the agent's own idea. Arming remains the owner's: the agent arms a draft on his words, like his Approve click."
  - "Every check lives in C#. Observation Mode and the standard profile have no execution tool."
  - D-001's earlier amendment by D-060 (Ultra) stands. D-050's "Sim and Playback only" and its sentence "C# refuses a live account at every
    order call" are **replaced**: the old `Guard` is removed.
- **D-063 · No live gate (amends D-020, D-050; retires `allowLive`, S10/A5/T3 and `LIVE_DISABLED`).** "The software operates identically on
  every account. Whether an account is real is not the software's business. The trader tests on Sim by his own choice and then does the
  same on live; he is the last guard. The nets that remain: the contract ceiling, the request ledger and reconciliation, the outcome
  states, the Agent switch (D-039), the Plans and Orders switches, and the daily-loss guard when he turns it on." The D-041 exception to
  D-001 stands and now applies to every account that has the guard on.
- **D-064 · Idempotency and outcome states.** "Every order-sending tool carries an agent-supplied `requestId`; the bridge ledger
  answers a repeat with the first result; a refusal before sending is not pinned; a restart makes in-flight actions `unknown`.
  Outcome states are requested, accepted, pending, completed, rejected, unknown. A submitted order is not a fill."
- **D-065 · Entry size and stop policy (partly supersedes D-003).** "Every entry operation takes an explicit quantity (the default of 1
  contract is the agent's, not the bridge's; risk sizing only when the trader asks) and requires an explicit stop from the caller;
  the bridge never invents either. The agent's own default dollar stop is agent-side knowledge and is **not** Ultra's D-061 default,
  which stays Ultra-only. A plan created by `enter_position` may use `fixed` sizing and no `maxRiskUsd`; agent-drafted entry plans keep D-003."
- **D-066 · Contract ceiling is the owner's, in the window.** "Caps single orders and the net position per account+instrument;
  direct operations are refused (`QTY_ABOVE_CEILING`) rather than cut; risk-sized entries keep D-017's cut and report it. Set in
  Settings, applied at once, persisted, never by the agent, never through `propose_setting_change`. Empty = none (D-061)."
- **D-067 · Profiles, Observation Mode and the notice tool.** "Three profiles; money tools opt-in; the observer is a positive
  allow-list; the notice tool is silent display only; Kaze's rules for text apply."
- **D-068 · Daily-loss guard is a per-account toggle (amends D-041).** "The trader turns the guard on or off per account in Settings,
  with the limit kept. Off: no limit needed, the guard does nothing. On: D-041 as designed, identical on every account. Persisted. An
  existing limit migrates as on; no record is off."
- **D-069 · Strategies are manual buttons; conditional instructions are manage plans.** "The bridge does not detect or refuse anything
  because of who placed an order or which strategy runs. The one remaining refusal, `MANAGER_BUSY`, concerns the bridge's own armed
  management plans. 'If X, do Y' is a management plan armed on the trader's instruction; gaps are listed in the spec."

Also for WP-B0b: CLAUDE.md Rule 3 rewrite, `design/TOOLS.md` hard-rule paragraph and §0 retry paragraph, API.md §5.8 intro ("There
is no HTTP route that arms…"), §10 (route list and forbidden-word text), PLANS.md S6/S10/A5/T3 text (S10, A5, T3 deleted), D-020's text,
D-041's "does not reach live until the owner switches it on" sentence.

---

## 9. C# versus TypeScript, installs, order and estimates

### 9.1 Split

**TypeScript (MCP server, no NinjaTrader needed):** profiles (`index.ts`, `server.ts`, `tools/index.ts`), `tools/execution.ts` with
zod schemas and the reconcile-retry rule, `tools/notices.ts`, observer variant of `draft_plan`, `result.ts` mapping of states
to `isError`, the fake bridge (`world.ts`, `book.ts`, trade/notice routes), tests and vectors.

**C# core (`core/src`, cloud-testable):** `Trade/` (`RequestLedger`, `TradeGate`, `ActionResult`, `NoticeRules`, ceiling rule),
`TradeSettings` (`maxQtyCeiling`), `RiskSettings` + `DailyLossGuard` (the toggle and its migration), deletion of `LiveChecks` S10,
`ArmChecks` A5, `TriggerChecks` T3 and `BridgeConfig.AllowLive` behavior, `PlanStore` reject-by-agent, `armedBy: "agent"` and
`Continue` reachable from `arm_plan`, `Routes.cs`, `ErrorCode`, `AvatarCalls`, `StatusWire` (`dailyLoss[].guard`).

**C# AddOn (unchecked until NinjaTrader compiles it):** `OrderGateway.cs` (**remove `Guard`**, direct primitives), `TradeHandler.cs`,
`DirectTrade.cs` (sequencing with rollback; calls only `OrderGateway`), `PlansHandler` (arm/reject/continue entry points),
`DailyLossWatch` (the toggle; no kind test), `ManageRunner` (remove the two kind checks), `BridgeHost` (route registration, profile
header), `TradeSettingsPane.cs` + `BridgeWindow.cs` (Settings: ceiling, daily-loss limit and toggle; Controls label "On"),
`AvatarFeed`/`KazeFloat`/`KazeView` (notice).

**Gone from the first draft (less C#):** live accounts class and pill, `MayTrade`/`MayBackstop`, tri-state kind, `owner`/`stopOwners` and
`strategies` wire fields, external-manager list and its window, strategy detection, the `external` entry path.

### 9.2 What needs an install and a reload

- **TypeScript only (B1, B2, and the TS half of B5):** rebuild the MCP server and open a new Claude Code conversation. No
  NinjaTrader install, no chart reload, nothing disarmed.
- **Any C# AddOn change (B3, and B5's C# half):** one `install-addon.ps1 -Live` run. A recompile disarms armed plans and install exit
  3 refuses while a plan is triggered. The bridge reloads helper charts without strategies itself (D-032/D-054); **a chart running a
  strategy (the 30-second strategy chart) needs the owner's F5, which restarts the strategy.** Installs happen only when the
  owner is flat, nothing is armed, outside 09:30–11:00, and he says go (WP-B4, local session). Keep all C# in **one** install:
  bundle B5's C# half into B3 unless the owner wants Kaze notices earlier (then one extra install, same rules).
- The ceiling and the daily-loss toggle live in the window and persist: **no reload to change them** once installed.

### 9.3 Order and estimates (builder sessions)

| Package | Content | Estimate | Needs install |
|---|---|---|---|
| B0b | decision text (§8) + doc changes (§9.5), owner approves | 0.5 | no |
| B1 | fake world + book + routes for every operation + shared vectors + public-safe scan (no live/ownership logic) | 1.5 | no |
| B2 | tools + profiles + `requestId` + reconcile-retry + observer allow-list + test amendments (§7.1 TS rows) | 1.5 | no |
| B5 | `send_notice` TS + rules vector (TS+C#), C# route + Kaze display | 1 | C# half yes |
| B3a | core: ledger, gate, ceiling, daily-loss toggle + migration, delete the live gate, routes, error codes, core tests | 1.5 | yes (with B3b/c) |
| B3b | AddOn: `OrderGateway` direct primitives and `Guard` removal, `DirectTrade`, `TradeHandler`, `PlansHandler` arm/reject/continue, enter-now plan builder | 2 | yes |
| B3c | window: Settings ceiling + daily-loss limit and toggle | 0.5 | yes |
| B3d | route test amendment, status wire, docs sync, optional scoped key | 0.5 | yes |
| B4 | install, F5, Sim101/Playback101 drills per operation and the probes of §4.1 (local session) | 0.5 | the install |
| **Total** | | **9.5** (was 11) | |
| B6 (optional) | `retrace` condition and best-price tracking in `ManageEngine` for percent pullback (§4.2 gap 1), only if the owner wants it (Q6) | +1.5 | yes (its own install) |

Order: **B0b → B1 → B2 → B5 (TS) → B3a → B3b → B3c → B3d → B4** (B6 later, optional). B1 first so B2 and the agent client's own tests have
something to run against; B3 last because only it needs an install.

### 9.4 Unverified (collected)

NinjaTrader behaviour of `Account.Flatten` and order changes on any broker account type; live-order latency against the F3 3 s stop
window; who places the stop when the owner's strategy buttons are on and he enters with no stop (P-sync-1); the strategy's behaviour after a
partial exit or a flatten; ATM stops on partial close; whether the daily-loss guard, not the live gate, explains "cannot trade with no
limit" (§1.5); how a bridge-built plan avoids the draft pop-up; the plan engine's exact behavior for the conditional exits of §4.2
(inferred from PLANS.md, not re-read in code); window layout and Kaze display (UI built blind).

### 9.5 Doc changes the main session applies (this task did not edit them)

`design/DECISIONS.md` D-062–D-069 (§8); `design/TOOLS.md` (hard-rule paragraph; §0 retry and annotations table; index rows 39–49;
Desc texts §2.7; `draft_plan` Desc: scope the `trade.defaultStopUsd` sentence to Ultra and mention `arm_plan`); `design/API.md`
(§4 codes, §5.1 status: `dailyLoss[].guard`, `config.allowLive` deprecated constant, §5.4 `action.changed`, §5.8 intro, new §5.11 Trade
and notices, §8 `actions.json`, `risk.json` and `trade-settings.json` keys, `session.json` observer key if built, §10 route list and
exception text, §5.3 `origin` note); `design/PLANS.md` (delete S10/A5/T3, S6 fixed sizing for bridge-built entry plans, `armedBy`,
`REJECTED_BY_AGENT`, `DISARMED_BY_FLATTEN`, `held` Continue by `arm_plan`); `CLAUDE.md` Rule 3 ("never touches orders" and "live accounts
stay off until `allowLive`") and KICKOFF-RESUME, README, `docs/GUIDE.md`; `design/SESSIONS.md` block (Established / Found / Decided /
Open-next); `design/PENDING-TESTS.md` (probes §4.1, drills per operation); `CHANGELOG.md`.

---

## 10. Defaults chosen (change on request) and open questions

### 10.1 Defaults I chose (not asked; each is easy to reverse)

- Money tools exist only in the `trader` profile; the default profile is `standard` (today's surface). (Q3 asks.)
- A loosening stop move needs `allowLoosen: true` from the caller.
- `flatten_account` also disarms the account's armed/held plans.
- `close_position`/`flatten_account` cancel every working order of the instrument/account, whoever placed it, as NinjaTrader's Flatten does.
- Over-ceiling explicit quantities are refused, not reduced; a risk-sized entry is reduced and the cut reported.
- Dry mode blocks every direct operation (`ORDERS_DRY`); `arm_plan` still works in dry mode like his click.
- `arm_plan` on a `held` plan is the owner's Continue (same checks).
- Notice text follows the Kaze line rules exactly, including no acronyms (until Q2 is answered).
- Fault injection (set by hand for drills) is honoured on any account and warned about in Activity.
- The wire value `sim` of the Orders/Manage switches is kept for compatibility; the window label becomes "On".

### 10.2 Open questions (only genuinely open)

Answered by the owner and dropped: live pill persistence, a daily-loss limit before live, and closing a sync-managed position (the live
switch and ownership gating no longer exist), and the external-stop-missing question.

1. **Scoped observer key in C#.** Build it in B3 (small: a second token and a route scope table), or leave the observer boundary to registration and client settings? build now / later.
2. **Acronyms in notices.** The Kaze rule (the default here) bans capital-letter acronyms, which blocks level notices that name VWAP, EMA, PP (they must be spelled out). Relax it for notices only with capital tokens of up to 5 characters, relax it for a listed set of terms only, or keep it and spell out? relax ≤5 / list / keep.
3. **Profile default.** Keep money tools out of the default profile (default `standard`; his desk MCP config sets `NT8_MCP_PROFILE=trader`), or register them by default? opt-in / default.
4. **Ceiling range.** Keep the 1–50 range in the window field (about 10 needs nothing more), or widen it? keep / widen.
5. **Daily-loss guard default (new, A-13).** For an account with no record the guard is **off**; an account with a limit already in `risk.json` migrates as **on**; saving a first limit turns it on. Right, or should every account start on / off regardless? as proposed / all off / all on.
6. **Percent pullback (new, A-14).** "If it pulls back 10%" has no primitive today and "10%" is not defined (of price, of the open profit, of the move since entry). Build it (B6, about 1.5 sessions, own install) and say which measure, or leave it unsupported and use `{ r }` or chart levels? build (which measure) / unsupported.
7. **`MANAGER_BUSY` (new).** While a management plan the bridge armed is working a position, a direct stop move, add or partial exit is refused until that plan is disarmed (otherwise the plan goes `held ORDERS_CHANGED`). Keep the refusal, or let the direct call disarm that plan itself and say so? keep / auto-disarm.
8. **Restart and standing exits (new, A-11).** A restart disarms armed management plans (a NinjaTrader limit). After a restart may the agent re-arm his standing conditional exits on its own from his earlier instruction, or ask once? re-arm / ask.

---

*Verified-by-reading file list for traceability:* `addon/AddOns/AgentBridge/{OrderGateway,PlansHandler,DailyLossWatch,AccountsHandler,ChartReloader,StatusHandler,AvatarFeed,KazeFloat,TradeSettingsPane}.cs`,
`core/src/Control/{Switches,TradeSettings}.cs`, `core/src/Config/{BridgeConfig,RiskSettings}.cs`, `core/src/Risk/DailyLossGuard.cs`, `core/src/Plans/{PlanStore,LiveChecks,ArmChecks}.cs`,
`core/src/Plans/Engine/TriggerChecks.cs`, `core/src/Http/{Router,Routes}.cs`, `core/src/Avatar/{AvatarMoment,AvatarPhrases}.cs`,
`mcp-server/src/{server,index}.ts`, `mcp-server/src/tools/*.ts`, `mcp-server/src/fake/{server,state,plans,golden,main}.ts`,
`mcp-server/test/unit/{forbidden-tools,avatar-phrases,annotations,tools-plans}.test.ts`, `mcp-server/test/contract/{phase4-drafts,helpers}.ts`,
`core/tests/Http/RouteGuardTests.cs`, `shared/vectors/avatar/tool-phrases.json`, `shared/vectors/wire/accounts.json`, `design/{DECISIONS,API,TOOLS,PLANS,PENDING-TESTS}.md`.
