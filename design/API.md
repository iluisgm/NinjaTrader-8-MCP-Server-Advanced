# Bridge API — contract between the MCP server and the NinjaTrader AddOn

DRAFT — candidate documentation refresh, 2026-10-03. Checked against the current C# and TypeScript source.
The execution routes are implemented; real order behavior still needs the Playback probes in `PENDING-TESTS.md` §4c.
Wire shapes below follow the code. Source: `Routes.cs`, `StatusWire.cs`, `TradeHandler.cs` and `DailyLossGuard.cs`.

Transport and auth decided in **D-013**. Drawing rules: **D-014, D-024**. Plan disarm: **D-040** (replaced D-019).

---

## 1. Transport

| Item | Value |
|---|---|
| Protocol | HTTP/1.1, JSON (UTF-8), one request per connection (`Connection: close`). No chunked encoding; requests and responses carry `Content-Length`. |
| Listener | `System.Net.Sockets.TcpListener` bound to **`IPAddress.Loopback` (127.0.0.1) only**, never `Any`. Not `HttpListener` (it needs a URL ACL or admin for some prefixes, which is *inferred*; `TcpListener` avoids the question). |
| Port | `47651` default, set in the bridge config (§8). If the port is taken, the AddOn logs an error and shows it in the window. It never falls back to a random port. |
| Base path | `/v1/`. A breaking change means `/v2/`. `GET /v1/status` returns `apiVersion`, and the MCP server refuses to start tools if the major version differs. |
| Size limits | Request body ≤ 256 KB (`413 PAYLOAD_TOO_LARGE`). Response ≤ 8 MB. |
| Concurrency | At most 8 open connections; the 9th waits in the listen backlog. Handlers run on worker threads. Commands for one chart run one at a time, in order. |
| Events | Long-poll on `GET /v1/events` (§6). No WebSocket, no SSE. *Reason:* long-poll works over the same tiny HTTP code, survives reconnects with a sequence cursor, and can be tested with plain `curl`. |

## 2. Authentication and local hardening

1. **Token.** When the AddOn starts it creates a 32-byte random token (`RNGCryptoServiceProvider`),
   hex-encoded (64 chars), and writes the **session file** (§8) with `{ "port", "token", "pid", "startedAt", "apiVersion" }`.
   A new token is created on every NinjaTrader start. The file is written to a temp name and then renamed into place.
2. Every request must carry `Authorization: Bearer <token>`. The token is compared in constant time.
   Missing or wrong token → `401 UNAUTHORIZED`. `GET /v1/status` is **not** exempt.
3. **Browser and DNS-rebinding guard.** A request with an `Origin` header → `403 FORBIDDEN_ORIGIN`.
   `Host` must be exactly `127.0.0.1:<port>` or `localhost:<port>`, otherwise `403 FORBIDDEN_HOST`.
4. **Threat model, stated plainly.** Any process running as the same Windows user can read the session file
   and call the bridge. That is accepted: such a process could already read NinjaTrader's own files. This is
   why the observer profile alone is not an HTTP security boundary: a scoped observer key is not built.
   Execution routes can reach orders (D-062). The token stops other users, browsers and remote hosts.
5. The token never appears in logs, in the window, in error messages or in any response.

## 3. Conventions

- **Envelope.** Success: `{ "ok": true, "data": <payload>, "meta": { "bridgeTime": "<Time>", "apiVersion": "1.0" } }`.
  Error: `{ "ok": false, "error": { "code": "<CODE>", "message": "<one sentence>", "retryable": <bool>, "details": { ... } } }`.
- **Time** (`Time`): ISO-8601 string with milliseconds and the UTC offset of **NinjaTrader's display time zone**
  (Tools > Options > General), e.g. `2026-09-26T09:31:00.000-04:00`, so a bar time matches what is on the screen.
  Inputs accept any ISO-8601 string with an offset. A time without an offset → `400 INVALID_ARGUMENT`.
- **Prices** are JSON numbers already rounded to the instrument's tick (`Instrument.MasterInstrument.RoundToTickSize`, *inferred*).
- **Money** is a JSON number in the account currency, 2 decimals. `currency` sits next to it.
- **Instrument** is always NinjaTrader's `Instrument.FullName`, e.g. `"MNQ 12-26"`. Compare by `FullName`,
  never by reference (DESIGN §6). In a path, URL-encode it (`MNQ%2012-26`).
- **Period** (`Period`): `{ "type": "Tick"|"Volume"|"Range"|"Second"|"Minute"|"Day"|"Week", "value": <int ≥ 1> }`.
  Text form for query strings: `"30 Second"`, `"1 Minute"`, `"5 Minute"`.
- **chartId**: `"c1"`, `"c2"`, … assigned by the bridge per NinjaTrader `ChartControl` and never reused while
  NinjaTrader runs. It is meant to stay the same when the chart's period changes or its indicators reload
  (*inferred* that the `ChartControl` object survives those; probe T-031). It changes after a NinjaTrader restart.
- **indicatorId**: `"i<n>"`, the position of the indicator in the chart's indicator list at read time. Because it can
  shift, every call that changes an indicator also sends `expectName`. If the indicator at that position no longer
  has that name → `409 INDICATOR_CHANGED`.
- **`X-NT8Bridge-Tool`** (optional request header): the MCP tool name that caused the call. Used only to label lines
  in the window's Activity log. Never trusted for anything else.
- **`X-NT8Bridge-Client`** (optional request header, T-100): the MCP client's name from the `initialize` handshake
  (e.g. `claude-code`). Used only for the avatar's "via …" label and colour. The bridge keeps letters, digits, `.`,
  `_`, `-` and spaces, at most 32 characters; never trusted for anything else.
- **`X-NT8Bridge-Profile`** (optional request header, D-067): the MCP server's tool profile (`standard`, `trader` or `observer`). A label for the Activity log only; the bridge never
  trusts it (any process with the access key can send any value). The observer's real separation is that its server never registers an execution tool, and, if built (spec Q1), a scoped key.
- Unknown JSON fields in a request → `400 INVALID_ARGUMENT` (strict parsing: a misspelled field must not be silently dropped).
- Field names must never match the redaction pattern in §7.1. The schema below avoids them. `connection` is fine;
  `token`, `user`, `login` and similar are not.

## 4. Error codes

| HTTP | code | retryable | Meaning |
|---|---|---|---|
| 400 | `INVALID_ARGUMENT` | no | Bad or missing field, bad type, unknown field. `details.field` names it. |
| 401 | `UNAUTHORIZED` | no | Missing or wrong token. The MCP server re-reads the session file once, then gives up. |
| 403 | `FORBIDDEN_ORIGIN`, `FORBIDDEN_HOST` | no | §2.3. |
| 403 | `INDICATOR_DRAWING` | no | Tried to change or delete a drawing that belongs to an indicator or strategy (D-014). |
| 409 | `CONFIRMATION_REQUIRED` | no | A step needs the confirmation code from its dry run / request first, or the code is wrong or expired (user-drawing delete). |
| 404 | `NOT_FOUND` | no | Unknown route. |
| 404 | `CHART_NOT_FOUND`, `INDICATOR_NOT_FOUND`, `DRAWING_NOT_FOUND`, `PLAN_NOT_FOUND`, `INSTRUMENT_NOT_FOUND`, `ACCOUNT_NOT_FOUND`, `TEMPLATE_NOT_FOUND`, `SETTING_NOT_FOUND`, `ALERT_NOT_FOUND` | no | The named object does not exist. |
| 404 | `REQUEST_NOT_FOUND`, `ORDER_NOT_FOUND` | no | Unknown `requestId` (it never arrived, or it is older than 48 hours) or unknown `orderId` (or `expectName` does not match). |
| 409 | `REQUEST_ID_REUSED` | no | The same `requestId` was already used for another request (another tool or another body). Nothing was done. A refusal before anything was sent does not use the id up. |
| 409 | `ORDERS_DRY` | no | Controls: Plan orders is on DRY RUN, so no direct operation can send an order. `arm_plan` is not refused by it. |
| 409 | `PLANS_OFF`, `DAILY_LOSS_LIMIT` | no | The Plans switch is off (risk-increasing operations and arming), or the trader has the daily-loss guard on for that account and it is blocked (D-068; never when the guard is off). Closing, cancelling, flattening, scaling out and a tightening stop move stay allowed. |
| 409 | `POSITION_MISMATCH`, `NO_POSITION`, `ACCOUNT_NOT_CONNECTED`, `ACCOUNT_MISMATCH` | no | The position is not what `expectedPosition` says (or an entry finds it not flat), there is none, the account is not connected, or the plan or order belongs to another account than the one named. |
| 409 | `MANAGER_BUSY` | no | A management plan the bridge armed manages that position or stop (disarm it first, on the trader's instruction), **or** a plan the bridge started (`enter_position`, or `arm_plan` of an enter-now plan) is triggered there: its entry and its stop are still in flight, and an add, a trim, a close, a close out of the account or a stop move would make the plan close what it filled a second time (a reversed position). `details.planId`. Try again once the plan has ended. |
| 409 | `STOP_MISSING`, `STOP_AMBIGUOUS`, `STOP_CHANGED`, `WOULD_LOOSEN_STOP` | no | The position has no working protective stop, two or more work and the call did not say which, the stop is not at `expectedStopPrice`, or a stop move would loosen it without `allowLoosen: true`. |
| 409 | `ORDER_NOT_WORKING` | no | The order is already in a final state (`details.state`); nothing was cancelled by this call. |
| 409 | `STOP_WRONG_SIDE`, `STOP_TOO_CLOSE`, `STOP_TOO_FAR`, `STOP_UNRESOLVED`, `SETUP_OVERSIZED`, `RISK_EXCEEDED`, `WORKING_ORDERS_PRESENT`, `STALE_PRICE`, `POSITION_UNSETTLED`, `ENTRY_REFUSED` | no | An entry (or a stop move) failed a trigger-time check **before anything was armed or sent** (A-15): the same `requestId` can be corrected and sent again. `ENTRY_REFUSED` carries any other check in `details.code`. |
| 409 | `ARM_REFUSED` | no | Arming a plan was refused by an arm check (A1 to A13) that has no code of its own here; `details.code` names it (for example `NO_TRADE_WINDOW`, `HOST_CHART_NOT_LIVE`). Nothing was armed. |
| 409 | `HELPER_MISSING` | no | The chart has no Agent Bridge helper indicator. `details.chartId`. |
| 409 | `CHART_LOADING` | yes | The chart or helper is still loading data. Retry after `details.retryAfterMs`. |
| 409 | `CHART_NOT_VISIBLE` | no | The chart is not on screen, so it cannot be captured (D-030), or its tab is not selected for a period change (§5.6). `details.reason`: `minimized`, `tabNotSelected` or `notOnScreen`, plus `details.window` / `details.tab`. The message says what the trader must do; ask them, then call again. |
| 409 | `INDICATOR_CHANGED` | no | See indicatorId above. |
| 409 | `PLAN_NOT_EDITABLE` | no | The plan is not a draft (armed or finished plans are immutable). |
| 409 | `REVISION_MISMATCH` | no | `baseRevision` is not the plan's current revision. |
| 413 | `PAYLOAD_TOO_LARGE` | no | §1. |
| 422 | `QTY_ABOVE_CEILING` | no | The request (or, for `arm_plan`, the plan's own `maxQty`) is above the contract ceiling the trader set in the Settings tab (A-16: refused, never cut). `details`: `requested`, `position`, `ceiling`, `allowed`. Nothing was sent. |
| 422 | `LIMIT_EXCEEDED` | no | A count or size above the limits in §9. |
| 422 | `SETTING_NOT_ALLOWED` | no | The key is not on the owner's allow-list. |
| 423 | `AGENT_PAUSED` | no | The trader switched the Agent off in the bridge window (D-039). Every route but `GET /v1/status`, `POST /v1/agent/pause` and `POST /v1/plans/disarm-all` answers this, before its handler runs. Only the trader can switch it on. |
| 501 | `UNSUPPORTED` | no | The feature has no working mechanism on this NinjaTrader build (probe result). `details.probe` names the task. |
| 503 | `NT_NOT_READY` | yes | NinjaTrader is starting or shutting down. |
| 504 | `TIMEOUT` | yes | A chart or UI operation did not finish within 5 s (screenshot: 10 s). |
| 500 | `INTERNAL` | no | Bug. The message is generic; the details go to the bridge log only. |

The trade routes of §5.11 (D-062 to D-069, approved 2026-10-03) added the codes from `REQUEST_NOT_FOUND` to `QTY_ABOVE_CEILING` above; `LIVE_DISABLED` (plan code S10, A5, T3) is retired: there is no live gate (D-063). MCP-side only, never on the wire: `OUTCOME_UNKNOWN`. A plan arm check or trigger check that is not an HTTP code of its own (for example `NOT_CONNECTED`, `SIZER_FAILED`) comes back as `ARM_REFUSED` or `ENTRY_REFUSED` with `details.code`.

## 5. Endpoints

Every endpoint needs the token (§2). Payloads show the `data` part of the envelope. `?` marks an optional field.

### 5.1 Status

**`GET /v1/status`** → Thread: worker (bridge state) + `Connection.Connections` read under lock (*inferred*).
```json
{ "apiVersion": "1.0", "bridgeVersion": "0.1.0", "ntVersion": "8.1.x.x",
  "startedAt": "<Time>", "displayTimeZone": "Eastern Standard Time",
  "connections": [ { "name": "Simulated Data Feed", "status": "Connected" } ],
  "helpers": { "ready": 3, "loading": 0 },
  "plans": { "draft": 1, "armed": 0 },
  "alerts": { "active": 2 },
  "switches": { "agent": true, "plans": true, "orders": "dry", "manage": "dry" },
  "config": { "maxQtyCeiling": 1, "allowLive": true },
  "features": { "barsRequest": true, "screenshot": true, "indicatorParameter": false,
                "indicatorVisibility": false, "chartPeriod": false, "chartTemplate": false,
                "alertTick": false, "alertBarClose": true } }
```
`features` says which mechanisms work on this build. Each flag is hard-coded in the AddOn from the probe results
(`design/PROBES.md`). A `false` feature makes its route return `501 UNSUPPORTED`.
`switches` reports Agent, Plans, Plan orders and Trade management in Controls (D-039, §5.10).
`config.allowLive` is a deprecated constant `true`; `allowLive` in the config file is parsed and ignored (D-063).
`config.maxQtyCeiling` is the current Settings value (`null` = none), bound by `TradeSettings.BindCeiling` (D-066).
When limits exist, `dailyLoss[]` has one entry per account with a limit: `{ account, guard: "on" | "off", status }`.
`status` holds `limitUsd`, `lossUsd`, `roomUsd`, `blocked`, `unknown`, `sessionStart` and `blockedAt`
(`DailyLossStatus.EntryJson`, D-068); the guard-off entry still reports its setting.
`connections` holds **only** the display name and status. Never the `Options` object, provider login, server or
account fields (D-007).

### 5.2 Charts and market data

**`GET /v1/charts`** → worker reads the helper registry. Charts without a helper are found by walking the open
chart windows on the UI dispatcher (*inferred*: `Application.Current.Windows` → `Chart` → `ChartControl`).
```json
{ "charts": [ {
  "chartId": "c1", "instrument": "MNQ 12-26", "period": { "type": "Minute", "value": 1 }, "periodText": "1 Minute",
  "window": "Chart - MNQ 12-26", "tab": "MNQ 1m", "helper": "ready",
  "lastBarTime": "<Time>", "barsLoaded": 4210, "tickSize": 0.25 } ] }
```
`helper`: `"ready" | "loading" | "missing"`. A `missing` chart can be listed but not read, drawn on or controlled.

**`GET /v1/charts/{chartId}`**: the chart's state, meaning its indicators and settings. Runs on the chart's UI dispatcher.
```json
{ "chart": { "...same fields as in /charts...": "" },
  "indicators": [ {
    "indicatorId": "i0", "name": "EMA", "displayName": "EMA(21)", "panel": 1, "visible": true,
    "parameters": [ { "name": "Period", "type": "int", "value": 21, "min": 1, "max": null, "editable": true } ],
    "plots": [ "EMA" ] } ],
  "drawings": { "agent": 4, "manual": 2, "indicator": 1 } }
```
Parameter `type`: `"int" | "double" | "bool" | "string" | "enum" | "other"`. For `enum`, add `"options": [ ... ]`.
`other` (brushes, series inputs, nested objects) is read-only: `editable: false`, `value` is its `ToString()`.
`drawings` counts the chart's drawings by owner (§5.5): `manual` counts the hand-drawn ones (owner `user`). The key is
not `user` because that name matches the §7 redaction pattern (D-028).

**`GET /v1/charts/{chartId}/bars?count=200&before=<Time>&includeForming=true`**: the chart's own bars.
Runs inside the helper's `TriggerCustomEvent` (*inferred*: the safe way to read `Bars` from outside `OnBarUpdate`).
```json
{ "chartId": "c1", "instrument": "MNQ 12-26", "period": { "type": "Minute", "value": 1 },
  "columns": [ "t", "o", "h", "l", "c", "v" ],
  "bars": [ [ "2026-09-26T09:31:00.000-04:00", 20100.25, 20104.5, 20098.0, 20103.0, 812 ] ],
  "lastIsForming": true }
```
Oldest first. `t` is the bar's **close time**, NinjaTrader's convention (*inferred*). `count` 1–2000, default 200.

**`GET /v1/bars?instrument=MNQ%2012-26&period=5%20Minute&count=200`**: bars without an open chart, through
`BarsRequest` (*inferred* API; probe T-032). Same shape, with `"chartId": null` and `"source": "request"`. Use it only
when no chart shows that series. The chart is the reference (use case 2).

**`GET /v1/charts/{chartId}/indicators/values?ids=i0,i2&count=1`**: plot values, aligned with bar times.
```json
{ "chartId": "c1", "times": [ "<Time>" ],
  "indicators": [ { "indicatorId": "i0", "name": "EMA", "displayName": "EMA(21)",
                    "plots": [ { "name": "EMA", "values": [ 20101.75 ] } ] } ] }
```
`ids` omitted → all indicators. `count` 1–500, default 1 (the last closed bar). A value NinjaTrader reports as not
set is `null`. `includeForming=true` adds the forming bar.

**`GET /v1/charts/{chartId}/screenshot?maxWidth=1600`**: runs on the chart window's dispatcher,
NinjaTrader's own `Chart.GetScreenshot(ShareScreenshotType.Chart)`, the Save Chart Image capture (PROBES §P7).
```json
{ "chartId": "c1", "mime": "image/png", "width": 1600, "height": 900, "base64": "<...>" }
```
`maxWidth` 400–2400. A PNG larger than 4 MB is downscaled until it fits. Only a chart on screen can be captured
(PROBES §P7): a minimized window or an unselected tab → `409 CHART_NOT_VISIBLE`. The bridge never switches tabs or
restores windows to take the picture.

**`GET /v1/instruments/{fullName}`**
```json
{ "fullName": "MNQ 12-26", "masterName": "MNQ", "tickSize": 0.25, "pointValue": 2.0, "currency": "USD",
  "tradingHours": "CME US Index Futures ETH", "lastPrice": 20103.0, "lastPriceTime": "<Time>" }
```

### 5.3 Accounts: read-only

Threads: worker reads NinjaTrader account collections under the documented locks (*inferred*: `lock (Account.All)`,
`lock (account.Positions)`, `lock (account.Orders)`).

**`GET /v1/accounts`**
```json
{ "accounts": [ { "name": "Sim101", "kind": "sim", "connection": "Simulated Data Feed", "connected": true,
  "currency": "USD", "cashValue": 50000.00, "realizedPnl": 0.00, "unrealizedPnl": -12.50, "settling": false } ] }
```
`kind`: `"sim" | "live"`. Worked out from the account's provider (*inferred*: `Provider.Simulator` means sim; probe T-034).
If the bridge cannot tell, it returns `"live"`. `kind` is information only: no execution check depends on it, and orders work on every account (D-063).
`settling`: `true` when this account had an execution in the last 1000 ms. Realized plus unrealized double-counts
for a moment after a fill (DESIGN §6), so P&L read while `settling` must not be trusted.

**`GET /v1/positions?account=Sim101`** (`account` optional → all accounts)
```json
{ "positions": [ { "account": "Sim101", "instrument": "MNQ 12-26", "side": "short", "qty": 1,
  "avgPrice": 20100.00, "unrealizedPnl": -6.00, "settling": false, "lastFillTime": "<Time>" } ] }
```
Flat positions are left out. `settling` works as above, per account and instrument (`Account.Positions` lags fills by
about 250–450 ms, DESIGN §6).

**`GET /v1/orders?account=Sim101&state=working`** (`state`: `working` (default) | `all`, where `all` means today's)
```json
{ "orders": [ { "orderId": "<Order.OrderId>", "account": "Sim101", "instrument": "MNQ 12-26", "name": "Stop1",
  "action": "BuyToCover", "type": "StopMarket", "qty": 1, "filled": 0,
  "limitPrice": null, "stopPrice": 20150.00, "state": "Working", "oco": "<id or null>",
  "origin": "atm", "time": "<Time>" } ] }
```
`stopPrice` and `limitPrice` are read from the live `Order` object at request time, never from a cache (DESIGN §6).
`origin`: `"plan:<planId>" | "atm" | "strategy" | "manual" | "unknown"`. The current name classifier returns
`plan:<planId>` for `AB:p_<digits>:E/S/X/A` (entry, stop, exit, management add), `atm` for `Stop<digits>` or
`Target<digits>`, and `unknown` otherwise, including direct-action `AB:t_<digits>:…` names. This labels names only;
it is not proof of ownership or permission to act. `strategy` and `manual` are not inferred by this classifier.
The same classifier supplies order reads and `execution` / `order.changed` events. Type-checked, not run in NinjaTrader.

**`GET /v1/risk?account=Sim101`**: open risk per position. The math is in the C# core (`OpenRisk.Compute`), which is
unit-tested in the cloud.
```json
{ "risk": [ { "account": "Sim101", "instrument": "MNQ 12-26", "side": "short", "qty": 2, "avgPrice": 20100.00,
  "pointValue": 2.0, "currency": "USD",
  "stops": [ { "orderId": "…", "stopPrice": 20150.00, "qty": 2 } ],
  "protectedQty": 2, "unprotectedQty": 0,
  "riskToStops": 200.00, "settling": false,
  "notes": [] } ] }
```
Rules: a stop counts as **protective** if it is a working `StopMarket` or `StopLimit` on the closing side of the
position for the same instrument (compared by `FullName`) and account. `riskToStops = Σ (stopPrice − avgPrice) × dir × qty × pointValue`,
where `dir = +1` for a short and `−1` for a long, so a loss comes out positive. A stop already past break-even gives
a negative number (profit locked in). `unprotectedQty = max(0, qty − Σ stop qty)`. If `Σ stop qty > qty`, add the note
`"STOP_QTY_EXCEEDS_POSITION"`: those stops would reverse the position. If `unprotectedQty > 0`, add the note `"UNPROTECTED"`.

### 5.4 Events: long-poll

**`GET /v1/events?after=<seq>&types=bar.closed,execution&waitMs=20000`**
```json
{ "events": [ { "seq": 1043, "time": "<Time>", "type": "bar.closed",
                "data": { "chartId": "c1", "instrument": "MNQ 12-26", "period": { "type": "Minute", "value": 1 },
                          "bar": [ "<Time>", 1, 2, 0.5, 1.5, 100 ] } } ],
  "next": 1043, "gap": false }
```
- `after` omitted → returns nothing and `next` = the current sequence (use it to start listening). `waitMs` 0–25000,
  default 0. The call returns as soon as at least one matching event exists, or when the wait runs out (empty list).
- Ring buffer of the last 5000 events. If `after` is older than the buffer → `gap: true` (the client must re-read state).
  If `after` is **ahead** of the current sequence (a cursor from before a NinjaTrader restart or recompile) → at once,
  no events, `gap: true`, `next` = the current sequence.
- Types and their `data`:

| type | data |
|---|---|
| `bar.closed` | `chartId, instrument, period, bar` (one bar row, §5.2). Charts with a ready helper only. |
| `execution` | `account, instrument, action, qty, price, orderId, origin` |
| `position.changed` | `account, instrument, side, qty, avgPrice` |
| `order.changed` | `orderId, account, instrument, state, qty, filled, stopPrice, limitPrice, origin` |
| `connection.changed` | `name, status` |
| `helper.changed` | `chartId, helper` (`ready`/`loading`/`missing`) |
| `drawing.changed` | `chartId, tag, change` (`created`/`updated`/`deleted`) |
| `plan.changed` | `planId, state, revision, reason?` |
| `action.changed` | `requestId, actionId, action, state, final, account, instrument, planId, orderIds, filledQty` (§5.11) |
| `setting.proposal.changed` | `proposalId, status` |
| `alert.triggered` | `alertId, kind, instrument, condition, level, levelFrom, on, period, price, late, message` (§5.9); a condition alert (D-047): `alertId, kind, instrument, when, period, barTime, late, message` |

### 5.5 Drawings

Drawing kinds in v1: `zone` (rectangle between two prices over a time span), `hline` (horizontal line),
`hray` (horizontal ray starting at a time). The helper draws them with `Draw.Rectangle` and `Draw.HorizontalLine`
/ `Draw.Ray` (*inferred*; probe T-042) and redraws them from the bridge's drawing store whenever the helper loads,
so they survive reloads and restarts (§8).

**Tool kinds (D-034).** Besides `zone`, `hline` and `hray`, a drawing can be one of NinjaTrader's built-in tools, placed
by `anchors: [ { "time", "price" } ]`: `line`, `ray`, `extendedLine`, `arrowLine`, `rectangle`, `ellipse`, `fibRetracement`
(2 anchors); `triangle`, `fibExtension` (3); `vline` (1, time only); `regionX` (2, time only); `text` (1, plus `"text"` ≤ 200
characters); `marker` (1, plus `"marker"`: `arrowUp|arrowDown|dot|diamond|square|triangleUp|triangleDown`); `riskReward`
(anchor 0 = entry, anchor 1 = stop, plus `"ratio"` in (0, 20]). They take no top/bottom/price/from/to; their tags are
`AB_D_nnnn`; the list shows `anchors` (no `price` for time-only kinds) and the kind's extra. `PATCH` takes `moveTicks`,
`anchors: [ { "index", "price"?, "time"? } ]`, `text`, `marker`, `ratio`, `label`, `style`. For shapes (`rectangle`,
`ellipse`, `triangle`, `regionX`) `style.opacity` is the fill; lines are drawn fully opaque.

**Ownership rule (D-014, D-024).** Every drawing has an `owner`:

| owner | What it is | Agent may |
|---|---|---|
| `agent` | created through this API; tag starts `AB_` | change and delete |
| `user` | drawn by hand by the trader | **change** (move, restyle, D-024) and **delete**. Delete needs a confirmation code from a dry run (below). |
| `indicator` | created by an indicator or strategy (for example levels an indicator keeps drawing) | nothing: `403 INDICATOR_DRAWING` |

How the bridge tells `user` from `indicator` is *inferred* (drawing-tool properties; probe T-042). **If it cannot tell,
the drawing is `indicator`.** A user drawing that is deleted is written to the bridge log (type, tag, anchors, style)
so it can be redrawn by hand.

**`GET /v1/charts/{chartId}/drawings?owner=all`** (`agent` | `user` | `indicator` | `all`)
```json
{ "drawings": [ {
  "tag": "AB_Z_0007", "kind": "zone", "owner": "agent", "chartId": "c1", "instrument": "MNQ 12-26",
  "scope": "instrument", "top": 20150.0, "bottom": 20140.0, "from": "<Time>", "to": null,
  "label": "5m supply", "style": { "color": "#808080", "opacity": 20, "outline": "#808080", "outlineOpacity": 100, "width": 1, "dash": "solid" },
  "display": { "visible": true, "priceMarker": true, "layer": "default", "overrides": {} },
  "createdAt": "<Time>", "updatedAt": "<Time>" },
  { "tag": "<NT tag>", "kind": "user:HorizontalLine", "owner": "user", "chartId": "c1", "instrument": "MNQ 12-26",
    "anchors": [ { "time": "<Time>", "price": 20080.0 } ] },
  { "tag": "<NT tag>", "kind": "indicator:Text", "owner": "indicator", "chartId": "c1", "instrument": "MNQ 12-26",
    "anchors": [ { "time": "<Time>", "price": 20120.0 } ] } ] }
```

**`POST /v1/drawings`**: create one.
```json
{ "chartId": "c1", "kind": "zone", "scope": "chart",
  "top": 20150.0, "bottom": 20140.0, "from": "<Time>", "to": null,
  "label": "5m supply", "style": { "color": "#808080", "opacity": 20 } }
```
- `scope`: `"chart"` means every chart of this instrument **with the same period** (stored under `instrument + periodText`,
  so a second 1-minute chart shows it too, and closing a chart does not delete it). `"instrument"` means every chart of
  this instrument that has a helper.
- `zone` needs `top > bottom`; `hline` and `hray` need `price`; `hray` needs `from`. `to: null` extends to the right edge.
  `from: null` on a zone starts it at the first loaded bar.
- `style` fields are all optional: `color` `#RRGGBB` (default `#808080`), `opacity` 0–100 (default 20; the fill),
  `outline` `#RRGGBB`, `outlineOpacity` 0–100 (default 100; the border, D-070), `width` 1–5, `dash` `solid|dash|dot`.
  Colours are exactly six hex digits: an 8-digit colour such as `#4032CD32` is `INVALID_ARGUMENT` (set transparency with
  `opacity` / `outlineOpacity`). `outlineOpacity` is for kinds with a border (`zone`, `rectangle`, `ellipse`, `triangle`,
  `regionX`); on any other kind, and on hand drawings, it is `INVALID_ARGUMENT`. Fill and border change independently.
  The bridge freezes the WPF brushes it creates (DESIGN §6).
- Returns the created drawing (same shape as the list). Tags come from a counter: `AB_Z_nnnn` for zones, `AB_L_nnnn` for lines.

**`PATCH /v1/drawings/{tag}`**: change one agent or user drawing.
```json
{ "top": 20152.0, "moveTicks": null, "label": "…", "style": { "color": "#A0A0A0" } }
```
Any subset of `top, bottom, price, from, to, label, style`, **or** `moveTicks` (int, shifts every price by N ticks).
Sending both → `400`. Returns the updated drawing.
**User drawings** accept only: `moveTicks`; `anchors` (`[ { "index": 0, "price"?: n, "time"?: Time } ]`, same count as the
drawing has); `style` fields `color`, `width`, `dash`, `opacity` where the tool has that property (otherwise
`400 INVALID_ARGUMENT` naming the field). The old values are written to the bridge log before the change. How NinjaTrader
applies a change to a hand drawing (anchor and stroke properties, then a redraw) is *inferred*; probe T-042.

**`POST /v1/drawings/delete`**
```json
{ "tags": [ "AB_Z_0007" ] }
```
or
```json
{ "filter": { "chartId": "c1", "instrument": "MNQ 12-26", "kind": "zone", "owner": "agent",
              "createdAfter": "<Time>", "createdBefore": "<Time>" }, "dryRun": true }
```
- Exactly one of `tags` or `filter`. A filter must have at least one field besides `owner`.
- `filter.owner`: `"agent"` (default) | `"user"` | `"agent_and_user"`. It never matches `indicator` drawings.
  `filter.kind` for user drawings is their NinjaTrader type (`"user:HorizontalLine"`); `createdAfter/Before` only work on
  agent drawings (NinjaTrader does not record when a hand drawing was made, *inferred*).
- A listed tag that is an indicator drawing → `403 INDICATOR_DRAWING` and nothing is deleted.
- **User drawings need two steps.** A dry run (`dryRun: true`) returns
  `{ "wouldDelete": [ { "tag", "owner", "kind" } ], "confirmId": "d_7f3a", "confirmExpiresAt": "<Time>" }`.
  The real call must repeat the same `tags`/`filter` **and** pass `"confirmId"`. It is valid for 120 s and only if the
  matched set is unchanged; otherwise `409 CONFIRMATION_REQUIRED`. Deleting only agent drawings needs no code.
- At most 200 matches; above that → `422 LIMIT_EXCEEDED`.
- Returns `{ "deleted": [ "<tag>" ], "dryRun": false }`.

**`POST /v1/drawings/display`** (D-070): hide or show agent drawings, price marker, layer, on all charts or one chart.
```json
{ "tags": [ "AB_Z_0007" ], "visible": false, "onChart": "c2" }
```
or `{ "filter": { "chartId": "c1", "kind": "zone" }, "visible": true }`.
- Exactly one of `tags` or `filter` (`chartId`, `instrument`, `kind`, `createdAfter`, `createdBefore`; **no** `owner`: this
  route covers the agent's own drawings only). At least one of `visible`, `priceMarker`, `layer`.
  `visible` and `priceMarker` are `true` | `false` | `"inherit"`; `layer` is `"behindBars"` | `"default"` | `"inherit"`.
  At most 200 drawings per call.
- Without `onChart` the **drawing's own value** is set and any per-chart override of that same property is removed (so
  "hide it" hides it everywhere it shows; `clearedOverrides` says how many were removed). With `onChart` (a chartId) only
  that chart's **override** is set; `"inherit"` removes it (needs `onChart`). Overrides are keyed by the chart's
  instrument and period (`"MNQ 12-26|30 Second"`), not by `chartId`, so they survive a restart; every chart with that
  instrument and period follows. With `onChart`, a drawing that does not show on that chart (scope `chart`, another
  period) is `INVALID_ARGUMENT` for `tags`, and left out for a `filter`.
- Hiding removes the painted object on that chart and keeps the record: tag, geometry, style and scope are unchanged,
  showing paints it again, and `list_drawings` still lists it with its `display`. **A hidden drawing still counts for
  plans and alerts that use it as a level** (they read the record, not the picture).
- `priceMarker` is for `hline` only (the price-axis label); `hray`, zones and the rest answer `501 UNSUPPORTED`.
  `riskReward` drawings and the trader's hand drawings answer `501 UNSUPPORTED`; indicator drawings `403 INDICATOR_DRAWING`.
  A `layer` NinjaTrader cannot apply answers `501 UNSUPPORTED` and changes nothing (never a silent no-op). **Today the real
  bridge refuses `"behindBars"` (`details.probe: "P15"`)** until a way has been verified on the PC (PROBES §P15).
- All-or-nothing; idempotent. `dryRun: true` returns the same body and changes nothing.
- Returns `{ "updated": [ { "tag", "kind", "display" } ], "scope": "drawing" | "chart", "appliedTo": null | { "instrument",
  "period", "chartKey" }, "changed": 1, "clearedOverrides": 0, "affectedPlans": [], "affectedAlerts": [], "dryRun": false }`.
  `changed` counts drawings whose display actually changed (0 on a repeat).
- **Plans and alerts (D-070 item 5).** `affectedPlans` (open plans: draft, armed, held, triggered) and `affectedAlerts`
  (active alerts) list those that use one of the drawings as a level: `{ "planId" | "alertId", "state", "drawings": [tag],
  "levelHidden": bool }`. `levelHidden` is true when a drawing is hidden **on the chart that plan or alert reads from**
  (a plan: its recorded host chart; an alert: its chart's instrument and period; a plan with no recorded chart: the
  drawing's own value). For a dry run it is where it would be. Reads of a plan (`GET /v1/plans`, `/v1/plans/{id}`) and of an
  alert (`GET /v1/alerts`) add `"levelHidden": true` and `"hiddenLevels": [ { "drawing", "path" } ]` **only while** a level
  is hidden; with nothing hidden the shape is unchanged. A hand drawing used as a level is never reported.

### 5.6 Control: live chart changes

Every one of these runs on the chart window's UI dispatcher, with the mechanisms of PROBES §P9 (built in T-053).
A mechanism the probe could not make work (the template) returns `501 UNSUPPORTED` with `details.probe = "P9"`. It never
falls back to editing files while NinjaTrader runs.
- **A chart that runs a strategy:** a parameter or period change would reload it, so it answers `501 UNSUPPORTED` with
  `details.probe = "P12"` until the owner picks A, B or C after T-061 (D-032, D-034). Visibility is not affected.
- **Parameter and period answer once the chart is ready again:** both restart the chart's helper; the bridge waits (up
  to 15 s) for the new helper, so the next call does not reach the old one. A read that still meets the old helper
  answers `409 CHART_LOADING` (retryable).
- **Period:** one toolbar serves every tab of a chart window and acts on the selected tab, so a chart whose tab is not
  selected answers `409 CHART_NOT_VISIBLE` (`reason: "tabNotSelected"`). The bridge never switches tabs.

**`POST /v1/charts/{chartId}/indicators/{indicatorId}/parameters`**
```json
{ "expectName": "EMA", "parameter": "Period", "value": 21 }
```
The value is checked against the parameter's `type`, its `min`/`max` (NinjaTrader `[Range]` attribute, *inferred*) and its
enum options. Returns the indicator in its new state (same shape as in `/charts/{id}`). The chart reloads that indicator,
so values are `CHART_LOADING` for a moment.

**`POST /v1/charts/{chartId}/indicators/{indicatorId}/visibility`**
```json
{ "expectName": "VOL", "visible": false }
```
Hiding is chosen over removing: it is reversible and keeps the indicator's settings. "Turn the volume panel off" means hide.

**`POST /v1/charts/{chartId}/period`**
```json
{ "period": { "type": "Minute", "value": 2 } }
```

**`GET /v1/templates/chart`** → `{ "templates": [ "Default", "LF 1m" ] }` (file names from NinjaTrader's chart-template
folder, extension removed. Only names are read, never the file contents).

**`POST /v1/charts/{chartId}/template`** → `{ "name": "LF 1m" }`

### 5.7 Platform settings: queued, never applied live

The bridge only **reads** allow-listed values and **records proposals**. Approve and Reject are buttons in the bridge
window. Applying happens offline with the `nt8bridge-apply` command-line tool, run by the owner while NinjaTrader is
closed (BUILD-PLAN T-058). No endpoint writes `Config.xml` or `UI.xml`.

The **allow-list** (`settings-allowlist.json` in the data folder, §8) is owned by the owner (task T-055, `BLOCKED: owner`).
Each entry is `{ "kind": "option"|"hotkey", "key": "<stable key>", "label": "…", "file": "Config.xml"|"UI.xml",
"xpath": "<exact element path>", "type": "bool|int|double|enum|string|hotkey", "options"?: [ ... ] }`.
Only the elements named by an `xpath` on the list are ever read. **Connection and account sections can never be on the
list:** the loader rejects any `xpath` that contains `Connection`, `Account`, `Password`, `User` or `Provider` (case-insensitive).

**`GET /v1/settings?kind=option`** → `{ "settings": [ { "kind", "key", "label", "type", "value", "options"? } ] }`
(The value is read from the file on disk, so it shows what NinjaTrader loaded at start or saved last.)

**`GET /v1/settings/proposals?status=proposed`**
```json
{ "proposals": [ { "proposalId": "s_0003", "kind": "hotkey", "key": "hotkey.drawHorizontalLine",
  "from": "None", "to": "Ctrl+H", "reason": "Owner asked in chat", "status": "proposed",
  "createdAt": "<Time>", "decidedAt": null, "appliedAt": null, "error": null } ] }
```
`status`: `proposed → approved | rejected`; `approved → applied | failed` (set by the apply tool). A newer proposal for
the same key moves the older, still-undecided one to `superseded`.

**`POST /v1/settings/proposals`** → `{ "kind": "hotkey", "key": "hotkey.drawHorizontalLine", "value": "Ctrl+H", "reason": "…" }`.
The value is checked against the entry's `type`. Returns the new proposal.

### 5.8 Plans: draft, check, agent disarm

The plan schema, lifecycle and checks are in `PLANS.md`. The window can arm a plan; `arm_plan`
uses §5.11 on the trader's explicit instruction (D-062). A held plan can continue through that same route.
`reject_draft` archives a draft; `disarm_plan` stops an armed or held plan in one call (D-040).
The engine triggers plans and sends their orders inside NinjaTrader. The complete route list in §10 is checked by tests.

| Route | Body → data | Notes |
|---|---|---|
| `GET /v1/adapters` | → `{ "adapters": [ AdapterInfo ] }` | PLANS.md §6 |
| `GET /v1/plans?state=draft,armed` | → `{ "plans": [ Plan ] }` | `state` optional. Default: every plan not finished more than 24 h ago. |
| `GET /v1/plans/{planId}` | → `{ "plan": Plan, "history": [ { "time", "state", "reason"? } ] }` | |
| `POST /v1/plans` | `PlanDraft` → `{ "plan": Plan, "issues": [ Issue ] }` | Creates `state: draft`, `revision: 1`. A draft with `error` issues is still saved but **cannot be armed**. A schema (S1) failure saves nothing: `400 INVALID_ARGUMENT` with `details.issues` (PLANS.md §5.1). |
| `PUT /v1/plans/{planId}` | `{ "baseRevision": 3, "plan": PlanDraft }` → as above | Draft only (`409 PLAN_NOT_EDITABLE`). `revision` +1. |
| `DELETE /v1/plans/{planId}` | → `{ "deleted": "<planId>" }` | Draft only (`409 PLAN_NOT_EDITABLE` otherwise). |
| `POST /v1/plans/{planId}/disarm` | `{}` → `{ "plan": Plan }` | `armed` or `held` (D-023) → `disarmed`, reason `DISARMED_BY_AGENT`. Any other state (it triggered meanwhile, a draft, already ended) → `409 PLAN_NOT_EDITABLE`, nothing changed. Never closes a position or cancels an order. |
| `POST /v1/plans/check` | `{ "planId": "…" }` **or** `{ "plan": PlanDraft }` → `CheckResult` | Dry run against the market right now. Touches nothing. PLANS.md §5. |

**`hostChart` (T-139).** A read-only field of the plan in `draft_plan`, `get_plan` and `list_plans`.
- It sits just before `planId`: `{ "instrument": "MNQ 12-26", "period": { "type": "Minute", "value": 1 } }` (the §3
  Period object, not text).
- It is `null` for a plan drafted before host-chart safety, or whose chart could not be read. Such a plan cannot be
  armed: redraft it.
- The bridge sets it from the chart `hostChartId` names when the draft is saved (`POST /v1/plans`) or replaced
  (`PUT /v1/plans/{planId}`).
- A draft that carries `hostChart` answers `400 INVALID_ARGUMENT` with the issue `UNKNOWN_FIELD hostChart`.
- `POST /v1/plans/check` adds `{ "id": "A13", "passed": bool, "detail": "…" }` to `checks[]` after the T lines.
  - On failure the detail is `HOST_CHART_CHANGED: written for … ; c5 is now …: redraft` or `HOST_CHART_UNKNOWN: …`, and
    `wouldEnter` is false.
  - A plan in the request body is judged against the chart a save would record now.
  - A management plan's check answers `armable: false`, `refusal` and `detail`.
- The window's Arm and Continue refuse with the same two codes (PLANS.md §5.2, A13).

**`timing` (T-140).** Every `Plan` in the list, get, create, replace and disarm answers ends with a `timing` object.
- It has all six keys, each a `Time` or `null` until it happens: `draftedAt` (= `createdAt`), `armedAt` (= `armedAt`),
  `triggerBarClose`, `firedAt`, `entryFilledAt`, `stopAcceptedAt`.
- The bridge writes it. A draft that carries it is refused (`UNKNOWN_FIELD`).
- `plans.json` stores the last four and, from the arm on, `clock` (`real` or `replay`: which clock `armedAt`,
  `triggerBarClose` and `firedAt` were read on; never on the wire). Older files have none and still load.
- **Clocks on a Playback account:** `armedAt`, `triggerBarClose` and `firedAt` are replay time; `draftedAt`,
  `entryFilledAt` and `stopAcceptedAt` are real time. Do not subtract across those two groups. The wire has no marker
  for this. The bridge records the kind of clock at the arm, and the card and the Activity line use it: they leave those
  intervals out when it is `replay`, and also when it is not known (a plan armed before it was recorded).
- **Downgrade:** once a plan is armed (it then carries `timing.clock`) or carries a stamp, a bridge built before T-140
  rejects `plans.json`.

### 5.9 Price alerts (approved 2026-09-28, D-035)

Design: DESIGN.md §8. The routes are in §10, `ALERT_NOT_FOUND` in §4 and `alert.triggered` in §5.4 (T-091). An alert
never reaches an order or a plan (D-001). Logic: `core/src/Alerts` (`AlertBook`, `CrossRule`).

**Alert** (the object every route returns):
```json
{ "alertId": "a_0003", "kind": "price", "instrument": "MNQ 12-26", "condition": "crossAbove", "level": 20150.0,
  "levelFrom": null, "levelAt": null,
  "on": "tick", "period": null, "message": "Back above the open", "sound": true, "popup": false,
  "state": "active", "watching": true, "notWatchingReason": null,
  "createdAt": "<Time>", "expiresAt": "<Time>",
  "endedAt": null, "endedReason": null, "price": null, "late": false }
```
- `condition`: `"crossAbove" | "crossBelow" | "cross"`. The cross rule is DESIGN.md §8.
- `on`: `"tick"` (every trade) | `"barClose"` (a closed bar of `period`, e.g. `{ "type": "Minute", "value": 1 }`; `null` for `tick`).
- `state`: `"active" | "triggered" | "removed" | "expired"`. `endedReason`: `null` while active, else `TRIGGERED`,
  `REMOVED_BY_AGENT`, `REMOVED_IN_WINDOW` or `EXPIRED`.
- `watching`: it can fire right now: a price feed for this instrument (and period) exists and, with `levelFrom`, the
  line was found. `notWatchingReason` (active and not watching, else `null`): `NO_PRICE_SOURCE`, or for `levelFrom`
  `CHART_NOT_FOUND`, `INDICATOR_NOT_FOUND`, `INDICATOR_AMBIGUOUS`, `PLOT_NOT_FOUND`, `DRAWING_NOT_FOUND`,
  `FIB_LEVEL_NOT_FOUND`, `NO_VALUE` (the line has no value yet, e.g. right after a restart). The alert stays active.
- `levelFrom` (D-046, `null` for a fixed level): the line the level follows (see `AlertSpec`). `level` is then the
  line's latest value (not tick-rounded) and `levelAt` when it was read.
- `price`: the price that fired it (the last price for `tick`, the bar's close for `barClose`). `late: true` = the first
  price after a NinjaTrader restart was already across the level.

| Route | Body → data | Notes |
|---|---|---|
| `GET /v1/alerts?state=active` | → `{ "alerts": [ Alert ] }` | `state`: `active` (default) \| `all` (active plus those ended in the last 24 h). |
| `POST /v1/alerts` | `AlertSpec` → `{ "alert": Alert, "notes": [ "<NOTE>" ] }` | Creates `state: active`. |
| `DELETE /v1/alerts/{alertId}` | → `{ "alert": Alert }` | Active → `removed`, reason `REMOVED_BY_AGENT`. An ended alert is returned unchanged. |

**`AlertSpec`** (strict: unknown fields → `400`):
```json
{ "instrument": "MNQ 12-26", "condition": "crossBelow", "level": 20100.0, "on": "barClose",
  "period": { "type": "Minute", "value": 1 }, "message": "1m close below the open", "sound": true, "popup": false, "expiresAt": null }
```
- `instrument` (`FullName`, compared by `FullName`) and `condition` are required, plus **exactly one** of `level`
  (> 0, rounded to the tick) or `levelFrom` (D-046) (`400`, field `level`).
- `levelFrom`: one of `{ "chartId", "indicator", "plot", "params"? }` (an indicator plot, found by type name and plot
  name; `params` such as `{ "Period": 21 }` picks one of several with the same name; a key that matches §7.1 is refused),
  `{ "chartId", "drawing", "edge": "top" | "bottom" | "price" }`, `{ "chartId", "drawing", "fibLevel": 61.8 }` (the
  percent as labelled on the chart). Errors name the field, e.g. `levelFrom.plot`. With `on: "tick"` the bridge reads
  the line every ~250 ms and every trade is compared with it; if the line moves through the last price the alert
  fires. With `on: "barClose"` (T-125b) each closed bar's close is compared with the line's value **on that bar** (a
  wick through the line does not count); the ~250 ms reads only update `level` for display. When
  the line is **redefined** (the first read after create or a restart, a line that was missing and is back, a new
  session, a moved drawing) the read only re-bases the side and never fires, so a jump is not "price reached it".
- `on` defaults to `"tick"`. `period` is required with `"barClose"` and forbidden with `"tick"` (`400`).
- `message` ≤ 120 characters, shown in NinjaTrader's Alerts log. `sound` defaults to `true`. `popup` (D-045) defaults to `false`; `true` opens a window in NinjaTrader
  when the alert fires, which stays until the trader clicks OK (the sound and the Alerts log line still happen).
- `expiresAt` defaults to the next session cutoff (`session.noTradeFrom`, 16:00 New York, D-021/D-025). It must be in the
  future and at most 7 days ahead (`400`).
- `notes`: `PRICE_ALREADY_ABOVE` (`crossAbove` and the known price is at or above the level) / `PRICE_ALREADY_BELOW`
  (`crossBelow`, at or below): it waits for a new cross. `NO_PRICE_SOURCE`: no chart feeds this instrument (or this
  instrument and period) right now.

**Errors:** `400 INVALID_ARGUMENT`, `404 INSTRUMENT_NOT_FOUND`, new **`404 ALERT_NOT_FOUND`** (unknown `alertId`),
`422 LIMIT_EXCEEDED` (100 active alerts), `501 UNSUPPORTED` for an `on` whose mechanism the probe could not make work
(`details.probe = "P11"`).

**Event** (§5.4): `alert.triggered` → `alertId, kind, instrument, condition, level, levelFrom, on, period, price, late, message` (a condition alert: `alertId, kind, instrument, when, period, barTime, late, message`).

**Status** (§5.1): `"alerts": { "active": n }`, and `features.alertTick` / `features.alertBarClose` from probe T-090.

**Routes** (in §10): `GET /v1/alerts`, `POST /v1/alerts`, `POST /v1/alerts/conditions` (D-047), `DELETE /v1/alerts/{alertId}`. No segment starts with a
forbidden word.

### 5.10 Controls: the Agent and Plans switches (D-039)

Controls includes Agent, Plans, Plan orders and Trade management. The agent can only turn Agent and Plans **off**. There is no route that
turns anything on (the segments `resume`, `enable` and `unpause` are forbidden, §10); only the trader's click does.

| Route | Body → data | Notes |
|---|---|---|
| `POST /v1/agent/pause` | `{}` → `{ "switches": { "agent": false, "plans": false }, "disarmed": 2 }` | Agent off, and Plans off with it. Afterwards every route but status and these two answers `423 AGENT_PAUSED`. Idempotent. |
| `POST /v1/ultra/off` | `{}` → `{ "ultra": false, "wasOn": true }` | D-060: Ultra off (the agent may switch it off; only the trader switches it on, in the Settings tab). Answers while the Agent is off. Idempotent. |
| `POST /v1/plans/disarm-all` | `{}` → `{ "switches": { "agent": true, "plans": false }, "disarmed": 2 }` | Plans off: every `armed` and `held` plan on every account → `disarmed` `DISARMED_ALL`; the window refuses Arm and Continue (`PLANS_OFF`) until the trader switches Plans on. `triggered` plans are not touched. Idempotent. |

`disarmed` counts the plans this call disarmed (0 when the switch was already off). Neither route sends, changes or
cancels an order.

### 5.11 Trade and notices (D-062 to D-069, implemented)

Source: `Routes.cs`, `TradeHandler.cs`, `DirectTrade.cs`, `RequestLedger.cs` and
`mcp-server/src/tools/execution.ts`, checked 2026-10-03. These routes are in §10 and in the C# router.
Their real order behavior is unverified here; Playback probes are in `PENDING-TESTS.md` §4c.
Every route answers `423 AGENT_PAUSED` while Agent is off. Every account uses the same execution checks (D-063).

| Route | Body → data | Notes |
|---|---|---|
| `POST /v1/plans/{planId}/arm` | `{ "requestId", "account", "revision", "hash" }` → `ActionResult` | The same code as the window's Approve (A1 to A13, daily-loss room when the guard is on, Plans switch on); `armedBy: "agent"`. A changed revision or hash → `409 REVISION_MISMATCH`; the account must equal the plan's (`ACCOUNT_MISMATCH`). On a `held` plan it is Continue. Allowed while Plan orders is DRY RUN (the plan then ends `DRY_RUN_WOULD_ENTER`). |
| `POST /v1/plans/{planId}/reject` | `{}` → `{ "plan": Plan }` | A draft ends `cancelled REJECTED_BY_AGENT` (`PLAN_NOT_EDITABLE` otherwise). No `requestId`: state-based. |
| `POST /v1/trade/enter` | `{ "requestId", "account", "instrument", "hostChartId", "side", "qty"? \| "riskUsd"?, "stop": StopSpec, "maxRiskUsd"? }` → `ActionResult` | Builds an enter-now plan and arms it in one call (PLANS.md §10). Exactly one of `qty` / `riskUsd`; `stop` is required (`price`, `ticks`, `usd` or `rule`). |
| `POST /v1/trade/scale-in` | `{ "requestId", "account", "instrument", "qty", "expectedPosition", "expectedStopPrice" }` → `ActionResult` | Add at market, then grow the one working stop to the whole position. |
| `POST /v1/trade/scale-out` | `{ "requestId", "account", "instrument", "qty", "expectedPosition" }` → `ActionResult` | Resize the stop first, then exit at market; restore on failure. `qty` below the position. |
| `POST /v1/trade/close` | `{ "requestId", "account", "instrument", "qty"?, "expectedPosition" }` → `ActionResult` | No `qty` = the whole position. |
| `POST /v1/trade/flatten` | `{ "requestId", "account", "instruments"? }` → `ActionResult` | Everything on the account: working orders cancelled, positions closed, armed and held plans disarmed (`DISARMED_BY_FLATTEN`). |
| `POST /v1/trade/cancel-order` | `{ "requestId", "account", "orderId", "expectName"? }` → `ActionResult` | One working order. |
| `POST /v1/trade/move-stop` | `{ "requestId", "account", "instrument", "expectedPosition", "to": { "price" } \| { "breakeven", "offsetTicks"? }, "expectedStopPrice"?, "orderId"?, "allowLoosen"?, "createIfMissing"? }` → `ActionResult` | A loosening move needs `allowLoosen: true` (`WOULD_LOOSEN_STOP` otherwise). |
| `GET /v1/trade/results/{requestId}` | → `ActionResult` | The ledger row; `404 REQUEST_NOT_FOUND` when never seen. |
| `POST /v1/notices` | `{ "text" }` → `{ "shown", "surfaces", "expiresInMs" }` | Silent display in Kaze's bubble and the Activity tab; the text follows Kaze's line rules (1 to 48 characters, a capital first and a full stop last, plain words). Shown, not an order. |

`requestId` is supplied by the caller (`^[A-Za-z0-9._:-]{8,64}$`), never generated by the bridge. The same id and body returns the first result with
`replayed: true`; the same id with another body is `409 REQUEST_ID_REUSED`; a refusal before anything was sent is not pinned.

**`ActionResult`** (the `data` of every trade route and of `GET /v1/trade/results/{requestId}`):
```json
{ "requestId": "<id>", "actionId": "t_0007",
  "action": "arm_plan | enter_position | scale_in_position | scale_out_position | close_position | flatten_account | cancel_order | move_stop",
  "state": "requested | accepted | pending | completed | rejected | unknown", "final": false,
  "sent": "no | yes | maybe", "replayed": false, "account": "Sim101", "instrument": "MNQ 12-26",
  "refs": { "planId": "p_0052", "orderIds": [ "AB:p_0052:E" ] },
  "fill": { "requestedQty": 1, "filledQty": 1, "avgPrice": 20000.0, "partial": false },
  "stop": { "orderId": "AB:p_0052:S", "price": 19950.0, "qty": 1, "state": "Working" },
  "before": null, "after": null, "reason": null, "warnings": [], "observedAt": "<Time>" }
```
`requested`: written to the ledger, not yet handed to NinjaTrader. `accepted`: NinjaTrader acknowledged the order(s), or the plan is armed; nothing is filled.
`pending`: sent, and still waiting after the call's wait budget. **A submitted order is not a fill.** `completed`: the intended end state was observed.
`rejected`: refused before sending (an error envelope, `sent: "no"`) or rejected by NinjaTrader with nothing done (`200`, `reason`). `unknown`: the bridge cannot
say (`sent: "maybe"`); the caller reads positions and orders. After a restart every in-flight row is `unknown` with reason `BRIDGE_RESTARTED`.
Wait budgets: arm 2 s, enter 8 s, scale in/out 8 s, close 6 s, flatten 8 s, cancel 3 s, move stop 3 s; later transitions come through `GET /v1/trade/results/...`
and the event `action.changed`.

**The gate** (one order of checks for every trade route; first failure wins): Agent on (`AGENT_PAUSED`) · ledger (`REQUEST_ID_REUSED`) · arguments (`INVALID_ARGUMENT`) ·
account exists and is connected (`ACCOUNT_NOT_FOUND`, `ACCOUNT_NOT_CONNECTED`) · Plan orders not DRY RUN (`ORDERS_DRY`; every direct operation and `enter` honour it, `arm`
does not) · for risk-increasing operations only: Plans switch on (`PLANS_OFF`), daily-loss room when the guard is on for that account (`DAILY_LOSS_LIMIT`), the contract
ceiling (`QTY_ABOVE_CEILING`) · state (`POSITION_MISMATCH`, `ACCOUNT_MISMATCH`, `MANAGER_BUSY`, `STOP_MISSING`, `STOP_AMBIGUOUS`, `STOP_CHANGED`, `STOP_WRONG_SIDE`, `STOP_TOO_CLOSE`, `WOULD_LOOSEN_STOP`,
`NO_POSITION`, `ORDER_NOT_FOUND`, `ORDER_NOT_WORKING`) · send. Cancel, close, flatten, scale out and a tightening stop move are risk-reducing and stay allowed while Plans is off or the
daily-loss account is blocked. There is no check on the account kind and none on who or what else manages a stop.

The error codes of these routes are in §4 (`ErrorCode.All` and that table are checked against each other by a test). `LIVE_DISABLED` is retired (D-063). MCP-side only, never on the wire: `OUTCOME_UNKNOWN`. `SCOPE_FORBIDDEN` exists only if the optional scoped observer key is built (spec Q1): it is not built, so it has no code.

## 6. What the MCP server does with events

The MCP server does not stream. The `get_events` tool (TOOLS.md) passes `after`/`types`/`waitMs` through, so an agent
can say "tell me when the next 1-minute bar closes" by calling with `waitMs`. Plans never depend on the agent seeing an
event: the plan engine runs inside NinjaTrader.

## 7. Credential redaction (D-007)

Three layers. Each one is enough on its own and is tested separately.

1. **Allow-list serialization (C#).** Responses are built only from the bridge's own DTO classes with explicit fields.
   Nothing reflects over or serializes a NinjaTrader object (`Connection`, `Account`, `Options`) directly. A code review
   check in every PC task: `grep` the AddOn source for serializing a NinjaTrader type.
2. **Outgoing scrubber (C#, `Redactor`).** Every response body goes through `Redactor.Scrub(json)` before it is written.
   It replaces the value of any key matching
   `(?i)^(pass(word)?|pwd|secret|token|api[-_]?key|access[-_]?key|user(name)?|login|credential|auth(orization)?)$`
   with `"[REDACTED]"`, at any depth, and adds `meta.redacted: <count>`. A count above 0 is logged as an **error** in the
   bridge log: it means layer 1 leaked.
3. **MCP-side scrubber (TS).** The MCP server runs the same key pattern over every bridge response before it reaches the
   agent, and logs a warning to stderr when it finds anything.

Also: the bridge log records method, path, status and duration only. **No bodies and no query values** except `chartId`.

## 8. Files outside NinjaTrader's folder

The bridge keeps its own files in **`%LOCALAPPDATA%\NT8AgentBridge\`** (the environment variable `NT8BRIDGE_DIR`
overrides it, for tests and unusual setups; the AddOn and the MCP server both honour it) and never writes inside `Documents\NinjaTrader 8`
(RULE 4). The one exception is the owner installing our source files into `bin\Custom` with the install script, with
NinjaTrader closed.

| File | Written by | Content |
|---|---|---|
| `session.json` | AddOn at start | `port, token, pid, startedAt, apiVersion`. Deleted on clean shutdown. |
| `bridge.config.json` | AddOn creates it with defaults; the owner edits it | `port` (47651), `maxQtyCeiling` (1, first-run seed only; Settings persists the active value), `allowLive` (legacy Boolean parsed and ignored, D-063), `minStopDistanceTicks` (4), `eventBuffer` (5000), `session` (`{ "noTradeFrom": "16:00", "noTradeTo": "18:00", "timeZone": "Eastern Standard Time" }`: New York wall-clock time with US daylight saving, independent of the display time zone, D-021/D-025); `faultInjection` (test hooks, T-080). **Not writable through the API.** |
| `drawings.json` | AddOn | agent drawing store (§5.5). `version` 2 (D-070) adds each drawing's `display` and `style.outlineOpacity`; version 1 files still load, and the first load of one copies it once to `drawings.pre-display.json`. Keys a build does not know are ignored. An invalid file is renamed `drawings.corrupt-<timestamp>.json` and the store starts empty (a build before D-070 does this to a version 2 file: put `drawings.pre-display.json` back) |
| `plans.json` | AddOn | plans and their history (PLANS.md) |
| `settings-allowlist.json` | owner | §5.7 |
| `settings-proposals.json` | AddOn (status to approved/rejected); `nt8bridge-apply` (to applied/failed) | §5.7 |
| `logs\bridge-YYYYMMDD.log` | AddOn | request log, errors, plan state changes |
| `alerts.json` | AddOn | price alerts (§5.9): active ones plus those ended in the last 7 days |
| `actions.json` | AddOn | the request ledger of §5.11: `{ requestId, actionId, tool, canonicalBodyHash, state, sent, pinned, result, createdAt, updatedAt }`, kept 48 h or 5000 rows; in-flight rows become `unknown BRIDGE_RESTARTED` after a restart |
| `trade-settings.json` | AddOn (the window's Settings tab) | Ultra, default stop/size/account, Chart Trader account selection, protected drawing types, and `maxQtyCeiling` (empty = none); `bridge.config.json`'s `maxQtyCeiling` becomes the first-run seed only |
| `risk.json` | AddOn (the window's Settings tab) | `dailyLossLimitUsd` per account (D-041); `dailyLossGuard` per account (`true` / `false`). Existing limits without a toggle record migrate to on; no limit means off (`RiskSettings.GuardOn`) |

Stores use a temporary file and replace the saved file. Recovery is store-specific: the request ledger sets aside an unreadable file;
`TradeSettings.Load` uses defaults with Ultra off and a warning; `RiskSettings.Load` clears unreadable limits and warns.
Recheck Settings after a recovery. These statements describe source behavior, not a restart probe result.

## 9. Limits

| Thing | Limit |
|---|---|
| bars per call | 2000 |
| indicator values per call | 500 bars |
| screenshot | maxWidth 2400, PNG ≤ 4 MB |
| agent drawings | 500 per instrument |
| delete per call | 200 |
| plans not finished (draft + armed) | 50 |
| active price alerts (§5.9) | 100 |
| events long-poll wait | 25 s |
| chart / UI operation | 5 s (screenshot 10 s) → `TIMEOUT` |

## 10. Route list (the complete, approved set)

The router test (T-013) checks that the registered routes are **exactly** these:

```
GET    /v1/status
GET    /v1/charts
GET    /v1/charts/{chartId}
GET    /v1/charts/{chartId}/bars
GET    /v1/charts/{chartId}/indicators/values
GET    /v1/charts/{chartId}/screenshot
GET    /v1/charts/{chartId}/drawings
POST   /v1/charts/{chartId}/indicators/{indicatorId}/parameters
POST   /v1/charts/{chartId}/indicators/{indicatorId}/visibility
POST   /v1/charts/{chartId}/period
POST   /v1/charts/{chartId}/template
GET    /v1/bars
GET    /v1/instruments/{fullName}
GET    /v1/accounts
GET    /v1/positions
GET    /v1/orders
GET    /v1/risk
GET    /v1/events
POST   /v1/drawings
PATCH  /v1/drawings/{tag}
POST   /v1/drawings/delete
POST   /v1/drawings/display
GET    /v1/templates/chart
GET    /v1/settings
GET    /v1/settings/proposals
POST   /v1/settings/proposals
GET    /v1/adapters
GET    /v1/plans
GET    /v1/plans/{planId}
POST   /v1/plans
PUT    /v1/plans/{planId}
DELETE /v1/plans/{planId}
POST   /v1/plans/check
POST   /v1/plans/disarm-all
POST   /v1/plans/{planId}/disarm
GET    /v1/alerts
POST   /v1/alerts
POST   /v1/alerts/conditions
DELETE /v1/alerts/{alertId}
POST   /v1/agent/pause
POST   /v1/ultra/off
POST   /v1/plans/{planId}/arm
POST   /v1/plans/{planId}/reject
POST   /v1/trade/enter
POST   /v1/trade/scale-in
POST   /v1/trade/scale-out
POST   /v1/trade/close
POST   /v1/trade/flatten
POST   /v1/trade/cancel-order
POST   /v1/trade/move-stop
GET    /v1/trade/results/{requestId}
POST   /v1/notices
```

The same test also fails if any **path segment** (text between `/`, case-insensitive) starts with `arm`,
`submit`, `flatten`, `close`, `cancel`, `execute`, `trigger`, `apply`, `resume`, `enable`, `unpause`, or `order` /
`position` (except the two read routes `GET /v1/orders` and `GET /v1/positions`, and the four money routes `POST /v1/plans/{planId}/arm`, `POST /v1/trade/close`, `POST /v1/trade/flatten` and `POST /v1/trade/cancel-order`). The last three keep any route from
switching the Agent or Plans back on (D-039).

The last eleven routes (D-062 to D-069, approved 2026-10-03; §5.11) take the list from 40 to 51: they arm a plan, reject a draft, and place, change or cancel an order **only when the trader's explicit instruction names the action**, on every account. Four of them start a segment with a word the guard above forbids (`arm`, `close`, `flatten`, `cancel`): they are listed openly in `Routes.MoneyRouteExceptions` beside the two read exceptions, and the router test checks that every route on that list is in the approved set and that nothing outside the two lists starts with a forbidden word. The forbidden words themselves do not change. Nothing is renamed to get around the guard.
