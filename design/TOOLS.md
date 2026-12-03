# MCP tool catalog

DRAFT — candidate documentation refresh, 2026-10-03. Checked against `mcp-server/src/tools/profiles.ts`,
`execution.ts`, `plans.ts` and the C# routes. Wire shapes are in `API.md`. Real execution behavior still needs Playback probes.

**Hard rule (D-062, approved 2026-10-03).** Execution requires the trader's explicit instruction naming the action.
The nine execution tools of §5d exist only in the opt-in `trader` profile. The default `standard` and the separate
`observer` profile contain none. Every account uses the same checks (D-063); every order call stays in `OrderGateway.cs`.
The forbidden-name test checks the explicit `EXECUTION_TOOLS` exceptions and rejects any other money tool.
`disarm_plan` remains a separate one-call action on the trader's instruction (D-040).

---

## 0. Conventions for every tool

- **Server name** `nt8`. Tools are `snake_case`. Inputs are zod schemas and **strict** (unknown keys are rejected).
  **Profiles (D-067):** the server has three profiles, chosen by `NT8_MCP_PROFILE` or `--profile`: `standard` (default; today's tools), `trader` (adds the §5d tools) and
  `observer` (a positive allow-list; the server is named `nt8-observer`). An unknown profile name stops the server at start; it never falls back to a wider profile.
- **Success** returns one MCP `text` content item holding the bridge's `data` object as compact JSON.
  **Structured results** (T-116): every read tool except `screenshot_chart` also declares an MCP `outputSchema` and
  returns the same object as `structuredContent`. The schemas (`mcp-server/src/tools/outputs.ts`) are loose on purpose:
  extra keys are allowed and only the fields in API.md are required, because the SDK turns a result that does not match
  into a tool error. They are checked against `shared/vectors/wire`, the fake, and the real bridge (contract
  `-t outputs`). *Unverified:* whether a client passes both copies to the model; on a large read (`get_bars`) that would
  cost the tokens twice. Check on the PC with the client in use.
  `screenshot_chart` returns an MCP `image` content item plus a one-line `text` item.
- **Failure** returns `isError: true` with the text `<CODE>: <message>` plus `details` as JSON when present. The codes are
  the bridge's (API.md §4), plus three raised by the MCP server itself:
  - `BRIDGE_UNREACHABLE`: no session file, or the connection was refused. Message: "NinjaTrader with the Agent Bridge AddOn is not running."
  - `BRIDGE_VERSION_MISMATCH`: the major version of `apiVersion` differs.
  - **D-064:** `OUTCOME_UNKNOWN`: an execution tool could not learn what happened (§5d). Message: "State unknown. Do not send it again with a new id. Read positions and orders, then say what you found."
- **Retries.** The MCP server retries **once** only when the error is `retryable` and the tool only reads
  (`TIMEOUT`, `CHART_LOADING`, `NT_NOT_READY`), after `details.retryAfterMs` or 500 ms. Tools that change something
  are never retried automatically.
  **Execution reconciliation (D-064):** the §5d execution tools are the one exception. After a transport failure the MCP server reads the result by the same `requestId`; if the
  bridge never saw the call it sends the same call once more with the same `requestId`; if there is still no answer the tool answers `OUTCOME_UNKNOWN`. This is safe only because the
  bridge ledger dedupes by `requestId`. The agent never re-sends under a new id on its own.
- **Descriptions** (the text the agent reads) are given below as **Desc**. Use them word for word: they carry the
  guidance that keeps the agent from guessing.
- **MCP annotations** are hints for the client, for example to auto-approve reads; every safety check stays in the
  bridge (D-001). Every tool sends `openWorldHint: false`, because it reaches only the local NinjaTrader. Read tools send
  `readOnlyHint: true`. A tool that changes something sends `readOnlyHint: false` plus the two hints in the table below:
  - *destructive*: it may change or remove what is already there (false means it only adds).
  - *idempotent*: the same call twice has no further effect.

  A unit test checks the table against the code.

  | Tool | destructive | idempotent |
  |---|---|---|
  | `draw_zone` | false | false |
  | `draw_line` | false | false |
  | `draw_tool` | false | false |
  | `update_drawing` | true | true |
  | `delete_drawings` | true | true |
  | `set_drawing_display` | false | true |
  | `set_indicator_parameter` | true | true |
  | `set_indicator_visible` | true | true |
  | `set_chart_period` | true | true |
  | `apply_chart_template` | true | true |
  | `propose_setting_change` | false | false |
  | `draft_plan` | true | false |
  | `discard_draft` | true | true |
  | `disarm_plan` | true | false |
  | `create_price_alert` | false | false |
  | `create_condition_alert` | false | false |
  | `remove_alert` | true | true |
  | `pause_agent` | true | true |
  | `disarm_all_plans` | true | true |
  | `ultra_off` | false | true |
  | `arm_plan` | true | false |
  | `reject_draft` | true | true |
  | `enter_position` | true | false |
  | `scale_in_position` | true | false |
  | `scale_out_position` | true | false |
  | `close_position` | true | false |
  | `flatten_account` | true | false |
  | `cancel_order` | true | false |
  | `move_stop` | true | false |
  | `send_notice` | false | true |
- **Thread** column values:
  `worker`: bridge state only, on the HTTP worker thread ·
  `acct`: NinjaTrader account collections, read under lock ·
  `chart-UI`: marshalled to the chart's `ChartControl.Dispatcher` ·
  `chart-bars`: inside the helper's `TriggerCustomEvent`, called from `chart-UI` ·
  `file`: bridge data files (API.md §8).
- **Kaze's lines (T-138).** Every tool needs the two lines Kaze says for it: add `{ tool, present, past }` to
  `shared/vectors/avatar/tool-phrases.json` **and** a row in `core/src/Avatar/AvatarPhrases.cs`. The present tense is shown
  while it works, the past tense when it is done. Use plain words, at most 48 characters, and no tool names, underscores,
  codes or plan ids. CI fails without both (core `AvatarPhrasesTests`, MCP `test/unit/avatar-phrases.test.ts`).

## 1. Index

| # | Tool | Phase | Bridge route | NT object touched | Thread |
|---|---|---|---|---|---|
| 1 | `bridge_status` | 1 read | `GET /v1/status` | `Connection.Connections` (name and status only), NinjaTrader version | worker |
| 2 | `list_charts` | 1 | `GET /v1/charts` | helper registry; chart windows | worker + chart-UI |
| 3 | `get_chart` | 1 | `GET /v1/charts/{id}` | `ChartControl` indicators and their properties | chart-UI |
| 4 | `get_bars` | 1 | `GET /v1/charts/{id}/bars` or `GET /v1/bars` | helper's `Bars`; `BarsRequest` | chart-bars; worker |
| 5 | `get_indicator_values` | 1 | `GET /v1/charts/{id}/indicators/values` | indicator `Values[]` series | chart-bars |
| 6 | `screenshot_chart` | 1 | `GET /v1/charts/{id}/screenshot` | `Chart.GetScreenshot` (PROBES §P7) | chart-UI |
| 7 | `get_instrument` | 1 | `GET /v1/instruments/{name}` | `Instrument`, `MasterInstrument`, last price | worker |
| 8 | `list_accounts` | 1 | `GET /v1/accounts` | `Account.All`, account values | acct |
| 9 | `get_positions` | 1 | `GET /v1/positions` | `Account.Positions` | acct |
| 10 | `get_orders` | 1 | `GET /v1/orders` | `Account.Orders` (read only) | acct |
| 11 | `get_open_risk` | 1 | `GET /v1/risk` | positions + working stops (read only) | acct |
| 12 | `get_events` | 1 | `GET /v1/events` | bridge event buffer | worker |
| 13 | `list_drawings` | 2 draw | `GET /v1/charts/{id}/drawings` | helper `DrawObjects`; drawing store | chart-UI + file |
| 14 | `draw_zone` | 2 | `POST /v1/drawings` | `Draw.Rectangle` via helper | chart-bars + file |
| 15 | `draw_line` | 2 | `POST /v1/drawings` | `Draw.HorizontalLine` / `Draw.Ray` via helper | chart-bars + file |
| 16 | `update_drawing` | 2 | `PATCH /v1/drawings/{tag}` | helper re-draw by tag | chart-bars + file |
| 17b | `draw_tool` | 2b (D-034) | `POST /v1/drawings` (tool kinds) | `Draw.Line`, `Draw.Rectangle`, `Draw.FibonacciRetracements`, … via helper | chart-bars + file |
| 17 | `delete_drawings` | 2 | `POST /v1/drawings/delete` | `RemoveDrawObject` by tag | chart-bars + file |
| 17c | `set_drawing_display` | 2c (D-070) | `POST /v1/drawings/display` | store `display`; the painter omits hidden drawings, sets `IsPriceMarkerVisible` on an hline, layer per probe P15 | chart-bars + file |
| 18 | `set_indicator_parameter` | 3 control | `POST …/indicators/{iid}/parameters` | indicator property + reload | chart-UI |
| 19 | `set_indicator_visible` | 3 | `POST …/indicators/{iid}/visibility` | indicator visibility | chart-UI |
| 20 | `set_chart_period` | 3 | `POST /v1/charts/{id}/period` | chart data series period | chart-UI |
| 21 | `list_chart_templates` | 3 | `GET /v1/templates/chart` | template folder (names only) | file |
| 22 | `apply_chart_template` | 3 | `POST /v1/charts/{id}/template` | chart template load | chart-UI |
| 23 | `list_platform_settings` | 3 | `GET /v1/settings` | allow-listed elements of `Config.xml` / `UI.xml` (read) | file |
| 24 | `propose_setting_change` | 3 | `POST /v1/settings/proposals` | proposal queue only | file |
| 25 | `list_setting_proposals` | 3 | `GET /v1/settings/proposals` | proposal queue | file |
| 26 | `list_plan_adapters` | 4 draft | `GET /v1/adapters` | adapter registry | worker |
| 27 | `draft_plan` | 4 | `POST /v1/plans` or `PUT /v1/plans/{id}` | plan store (draft only) | worker + file |
| 28 | `check_plan` | 4 | `POST /v1/plans/check` | reads market, position, bars; **no orders** | chart-bars + acct |
| 29 | `list_plans` | 4 | `GET /v1/plans` | plan store | worker |
| 30 | `get_plan` | 4 | `GET /v1/plans/{id}` | plan store | worker |
| 31 | `discard_draft` | 4 | `DELETE /v1/plans/{id}` | plan store (draft only) | worker + file |
| 32 | `disarm_plan` | 4 | `POST /v1/plans/{id}/disarm` | plan store: `armed`/`held` → `disarmed` | worker + file |
| 33 | *(retired by D-040: `confirm_plan_disarm`)* | — | — | — | — |
| 34 | `create_price_alert` | alerts | `POST /v1/alerts` | alert book; `Instrument` (tick size, last price) | worker + file |
| 35 | `list_alerts` | alerts | `GET /v1/alerts` | alert book | worker |
| 36 | `remove_alert` | alerts | `DELETE /v1/alerts/{id}` | alert book | worker + file |
| 36b | `create_condition_alert` | alerts (D-047) | `POST /v1/alerts/conditions` | alert book; the chart's bars, indicators, drawings at bar close | worker + file |
| 37 | `pause_agent` | controls (D-039) | `POST /v1/agent/pause` | Agent and Plans switches; plan store: `armed`/`held` → `disarmed` | worker + file |
| 38b | `ultra_off` | controls (D-060) | `POST /v1/ultra/off` | trade settings: Ultra off | worker + file |
| 38 | `disarm_all_plans` | controls (D-039) | `POST /v1/plans/disarm-all` | Plans switch; plan store: `armed`/`held` → `disarmed` | worker + file |
| 39 | `arm_plan` | trade (D-062) | `POST /v1/plans/{planId}/arm` | plan store: `draft` (or `held`) → `armed`, as the window's Approve; order code only through the engine | worker + file |
| 40 | `reject_draft` | trade (D-062) | `POST /v1/plans/{planId}/reject` | plan store: `draft` → `cancelled` `REJECTED_BY_AGENT` | worker + file |
| 41 | `enter_position` | trade (D-062) | `POST /v1/trade/enter` | an armed enter-now plan; entry and stop through the plan engine | worker + acct |
| 42 | `scale_in_position` | trade (D-062) | `POST /v1/trade/scale-in` | positions, working stop (market add, stop resize) | acct |
| 43 | `scale_out_position` | trade (D-062) | `POST /v1/trade/scale-out` | positions, working stop (resize, then market exit) | acct |
| 44 | `close_position` | trade (D-062) | `POST /v1/trade/close` | positions, working orders of the instrument | acct |
| 45 | `flatten_account` | trade (D-062) | `POST /v1/trade/flatten` | all positions and working orders of the account; its armed plans | acct + file |
| 46 | `cancel_order` | trade (D-062) | `POST /v1/trade/cancel-order` | one working order | acct |
| 47 | `move_stop` | trade (D-062) | `POST /v1/trade/move-stop` | the working protective stop | acct |
| 48 | `get_action_result` | trade (D-062) | `GET /v1/trade/results/{requestId}` | request ledger (read) | worker + file |
| 49 | `send_notice` | trade (D-062) | `POST /v1/notices` | Kaze's bubble and the Activity log; no order, no plan | worker |

Rows 39 to 49 are implemented (§5d). `standard` has 41 tools (40 + `set_drawing_display`, D-070), `trader` 52 and `observer` 28.
None of these eleven is registered in `standard`; `observer` includes only the result read and notice tools from this group.

## 2. Phase 1: read

### 1 `bridge_status`
- **Desc:** "Check that NinjaTrader and the Agent Bridge are running. Returns versions, data connections (name and status), how many charts have the helper, and plan counts. Call this first if anything fails. switches.orders/manage: "sim" = ON (orders go out on any account), "dry" = OFF. trade.defaultStopUsd is the Ultra default only. trade.defaultQty is the default size."
- **Inputs:** none.
- **Output:** API.md §5.1.
- **Failures:** `BRIDGE_UNREACHABLE`, `UNAUTHORIZED`, `BRIDGE_VERSION_MISMATCH`, `NT_NOT_READY`.

### 2 `list_charts`
- **Desc:** "List open NinjaTrader charts with their chartId, instrument, period and whether the Agent Bridge helper is on them. You need a chartId for every chart tool. A chart with helper 'missing' cannot be read, drawn on or changed: tell the user to add the 'Agent Bridge Helper' indicator to it."
- **Inputs:** none.
- **Output:** API.md §5.2 `charts[]`.
- **Failures:** `BRIDGE_UNREACHABLE`, `TIMEOUT` (walking the windows).

### 3 `get_chart`
- **Desc:** "Show a chart's indicators (with indicatorId, parameters, panel, visibility) and drawing counts. Use it before changing a setting: you need the indicatorId and the exact indicator name."
- **Inputs:** `{ chartId: string }`
- **Output:** API.md §5.2 `/charts/{id}`.
- **Failures:** `CHART_NOT_FOUND`, `HELPER_MISSING`, `CHART_LOADING`, `TIMEOUT`.

### 4 `get_bars`
- **Desc:** "Get OHLCV bars. Prefer chartId: those are exactly the bars on the trader's chart. Use instrument+period only when no open chart shows that series. Times are the chart's display time zone; each time is the bar's close time. lastIsForming=true means the last bar is still open."
- **Inputs:** `{ chartId?: string, instrument?: string, period?: string /* "1 Minute" */, count?: int 1..2000 = 200, before?: Time, includeForming?: bool = true }`. Exactly one of `chartId` or (`instrument` and `period`), otherwise `INVALID_ARGUMENT` (raised by the MCP server, the bridge is not called).
- **Output:** API.md §5.2 bars.
- **Failures:** `CHART_NOT_FOUND`, `HELPER_MISSING`, `CHART_LOADING`, `INSTRUMENT_NOT_FOUND`, `LIMIT_EXCEEDED`, `TIMEOUT`, `UNSUPPORTED` (if the `BarsRequest` probe failed).

### 5 `get_indicator_values`
- **Desc:** "Read indicator values exactly as the chart computed them (the number on the screen). Default: the last closed bar. Use get_chart first to find indicatorIds."
- **Inputs:** `{ chartId: string, indicatorIds?: string[], count?: int 1..500 = 1, includeForming?: bool = false }`
- **Output:** API.md §5.2 values.
- **Failures:** `CHART_NOT_FOUND`, `HELPER_MISSING`, `INDICATOR_NOT_FOUND`, `CHART_LOADING`, `TIMEOUT`.

### 6 `screenshot_chart`
- **Desc:** "Take a PNG picture of a chart as the trader sees it. Use it to check your work visually. Do not use it instead of get_bars or get_indicator_values for numbers. Only a chart on screen can be captured: if its window is minimized or its tab is not selected, ask the trader to show it, then try again."
- **Inputs:** `{ chartId: string, maxWidth?: int 400..2400 = 1600 }`
- **Output:** MCP `image` (`image/png`) + text `"c1 MNQ 12-26 1 Minute, 1600x900"`.
- **Failures:** `CHART_NOT_FOUND`, `CHART_NOT_VISIBLE` (window minimized or tab not selected: ask the trader to show it, then retry), `TIMEOUT` (10 s), `UNSUPPORTED`.

### 7 `get_instrument`
- **Desc:** "Tick size, point value, currency, trading hours and last price for an instrument, e.g. 'MNQ 12-26'. Use the tick size when a user says 'two ticks'."
- **Inputs:** `{ instrument: string }`
- **Output:** API.md §5.2 instrument.
- **Failures:** `INSTRUMENT_NOT_FOUND`.

### 8 `list_accounts`
- **Desc:** "List accounts with kind (sim/live), connection, cash and P&L. If settling=true a fill just happened and P&L may be double-counted for a moment: read again in a second."
- **Inputs:** none.
- **Output:** API.md §5.3 accounts.
- **Failures:** `NT_NOT_READY`.

### 9 `get_positions`
- **Desc:** "Open positions (flat ones are left out). settling=true means a fill happened in the last second and the position may not be updated yet."
- **Inputs:** `{ account?: string }`
- **Output:** API.md §5.3 positions.
- **Failures:** `ACCOUNT_NOT_FOUND`.

### 10 `get_orders`
- **Desc:** "Working orders (or today's orders with state='all'), with live stop and limit prices. Read only: you cannot change, cancel or place orders."
- **Inputs:** `{ account?: string, state?: "working" | "all" = "working" }`
- **Output:** API.md §5.3 orders.
- **Failures:** `ACCOUNT_NOT_FOUND`.

### 11 `get_open_risk`
- **Desc:** "Open risk per position: money lost if every protective stop fills, which quantity has no stop, and warnings such as stops larger than the position. Answers 'what's my open risk' and 'where is my stop'."
- **Inputs:** `{ account?: string }`
- **Output:** API.md §5.3 risk.
- **Failures:** `ACCOUNT_NOT_FOUND`.

### 12 `get_events`
- **Desc:** "Wait for or read recent NinjaTrader events: bar closes, fills, position/order changes, plan state changes, price alerts that fired. First call without 'after' to get the current cursor, then pass 'after' with waitMs up to 25000 to wait. gap=true means events were missed: re-read state."
- **Inputs:** `{ after?: int, types?: string[] /* API.md §5.4 */, waitMs?: int 0..25000 = 0 }`
- **Output:** API.md §5.4.
- **Failures:** `INVALID_ARGUMENT` (unknown type). The MCP client timeout for this call is `waitMs + 5 s`.

## 3. Phase 2: draw

Drawing rules (D-014, D-024): the agent's own drawings (`AB_` tags) and the trader's hand drawings can be changed
(moved, restyled) and deleted. Deleting hand drawings needs a dry run and a confirmation code. Drawings that belong to an
indicator can never be touched. **D-070:** the agent's own drawings can also be hidden and shown (`set_drawing_display`),
overall or on one chart, without deleting them; the trader's hand drawings are not covered.
The agent's drawings are saved by the bridge and
redrawn when a chart reloads or NinjaTrader restarts (API.md §5.5). Prices are rounded to the tick by the bridge.

### 13 `list_drawings`
- **Desc:** "List drawings on a chart. owner='agent' are yours (tag AB_…): you may change or delete them. The bridge keeps yours even when a chart is closed; to remove them use delete_drawings. owner='user' were drawn by hand by the trader: you may move and restyle them when asked, and delete them only after asking and confirming. owner='indicator' belong to an indicator: never touch them."
- **Inputs:** `{ chartId: string, owner?: "agent" | "user" | "indicator" | "all" = "all" }`
- **Output:** API.md §5.5 list.
- **Failures:** `CHART_NOT_FOUND`, `HELPER_MISSING`, `TIMEOUT`.

### 14 `draw_zone`
- **Desc:** "Draw a horizontal price zone (a rectangle between two prices) on a chart. scope='chart' shows it on every chart of this instrument with the same timeframe; 'instrument' on every chart of this instrument. The bridge keeps it: closing a chart does not delete it, and it comes back on any matching chart. 'to' omitted = extends to the right edge. Returns the tag. Keep the tag to move or delete it later."
- **Inputs:** `{ chartId: string, top: number, bottom: number, from?: Time, to?: Time, scope?: "chart"|"instrument" = "chart", label?: string ≤ 60, style?: { color?: "#RRGGBB", opacity?: 0..100, outline?: "#RRGGBB", outlineOpacity?: 0..100 /* border, D-070; zone/rectangle/ellipse/triangle/regionX */, width?: 1..5, dash?: "solid"|"dash"|"dot" } }`
- **Output:** the created drawing.
- **Failures:** `INVALID_ARGUMENT` (top ≤ bottom, bad colour), `CHART_NOT_FOUND`, `HELPER_MISSING`, `LIMIT_EXCEEDED` (500 per instrument), `TIMEOUT`.

### 15 `draw_line`
- **Desc:** "Draw a horizontal line at a price (kind='hline') or a horizontal ray starting at a time (kind='hray')."
- **Inputs:** `{ chartId: string, kind: "hline" | "hray", price: number, from?: Time /* required for hray */, scope?, label?, style? }` (same `scope`/`label`/`style` as `draw_zone`).
- **Output / Failures:** as `draw_zone`.

### 16 `update_drawing`
- **Desc:** "Change a drawing: new prices, times, label or style, or shift the whole drawing by moveTicks (e.g. 2 = up two ticks). Your draw_tool drawings (AB_D_…) change through anchors [{index, price?, time?}], text, marker or ratio. Works on your drawings (AB_…) and on the trader's hand drawings (for those: moveTicks, anchors, and style color/width/dash/opacity, e.g. 'make this line thicker'). Never on indicator drawings."
- **Inputs:** `{ tag: string, top?, bottom?, price?, from?, to?, label?, style?, moveTicks?: int, anchors?: [{ index: int, price?: number, time?: Time }] }`. `moveTicks` cannot be combined with price fields. `anchors` is for hand drawings only.
- **Output:** the updated drawing.
- **Failures:** `DRAWING_NOT_FOUND`, `INDICATOR_DRAWING`, `INVALID_ARGUMENT` (e.g. a style field this tool does not have), `HELPER_MISSING` (agent drawings: the store is updated anyway and shows once the helper is back; hand drawings: nothing changes).

### 17b `draw_tool` (D-034)
- **Desc:** "Draw one of NinjaTrader's drawing tools on a chart, placed by anchors (time + price; take the times from get_bars). tool: line, ray, extendedLine, arrowLine, rectangle, ellipse, fibRetracement (2 anchors); triangle, fibExtension (3 anchors); vline (1 anchor, time only); regionX (2 anchors, time only: a vertical band); text (1 anchor + text); marker (1 anchor + marker: arrowUp, arrowDown, dot, diamond, square, triangleUp, triangleDown); riskReward (anchor 0 = entry, anchor 1 = stop, + ratio = reward/risk). For horizontal zones and lines use draw_zone and draw_line. Returns the tag (AB_D_…); change it with update_drawing, remove it with delete_drawings."
- **Inputs:** `{ chartId: string, tool: "line"|"ray"|"extendedLine"|"arrowLine"|"vline"|"rectangle"|"ellipse"|"triangle"|"regionX"|"text"|"marker"|"fibRetracement"|"fibExtension"|"riskReward", anchors: [{ time: Time, price?: number }] (1–3, per tool), text?: string ≤ 200, marker?: string, ratio?: number (0, 20], scope?, label?, style? }`
- **Output:** the created drawing (`anchors` instead of top/bottom/price).
- **Failures:** `INVALID_ARGUMENT` (anchor count, a price on a time-only tool, a missing text/marker/ratio), `CHART_NOT_FOUND`, `HELPER_MISSING`, `LIMIT_EXCEEDED`, `TIMEOUT`.

### 17 `delete_drawings`
- **Desc:** "Delete drawings by tag list or by filter (chart, instrument, kind, owner, created before/after a time). Your own drawings (AB_…) can be deleted directly; use dryRun=true first when using a filter. To delete drawings the trader made by hand (for 'clean up my chart'): call with dryRun=true, show the user exactly what would be deleted and ask, and only if they say yes call again with the same tags/filter plus the confirmId you got (valid 2 minutes). Drawings that belong to an indicator can never be deleted."
- **Inputs:** `{ tags?: string[] ≤ 200, filter?: { chartId?, instrument?, kind?: string, owner?: "agent"|"user"|"agent_and_user" = "agent", createdAfter?: Time, createdBefore?: Time }, dryRun?: bool = false, confirmId?: string }`. Exactly one of `tags` or `filter`.
- **Output:** `{ deleted: string[], dryRun: bool }`.
- **Output:** dry run → `{ wouldDelete, confirmId?, confirmExpiresAt? }` (a code only when user drawings are included); real → `{ deleted, dryRun: false }`.
- **Failures:** `INDICATOR_DRAWING` (nothing is deleted), `CONFIRMATION_REQUIRED` (user drawings without a valid code, or the set changed since the dry run), `LIMIT_EXCEEDED`, `INVALID_ARGUMENT`.

### 17c `set_drawing_display` (D-070)
- **Desc:** "Hide or show your own drawings without deleting them, and set a horizontal line's price marker or a drawing's layer. Give tags, or a filter (chartId, instrument, kind, createdAfter, createdBefore; your own drawings only). visible: true | false. priceMarker: true | false (hline only: the label on the price axis). layer: 'behindBars' | 'default' (behindBars may answer UNSUPPORTED: then nothing changed). locked: true | false, the drawing's own lock (not per chart): every drawing you make goes behind the candles and is locked, so the trader cannot move it by accident; locked=false lets him drag it with the mouse and the bridge keeps the place he puts it; locked=true locks it again. Without onChart the setting applies to the drawing everywhere it shows. With onChart (a chartId) only that chart (its instrument + period) is changed and the drawing stays as it was on the others; 'inherit' removes that chart's override. A hidden drawing keeps its tag, geometry, style and scope, and list_drawings still lists it with its display; show it again with visible=true. A hidden drawing still counts as a level for plans and alerts that use it: the answer lists affectedPlans and affectedAlerts (levelHidden says whether a level is hidden where the plan or alert reads it), and get_plan, list_plans and list_alerts show levelHidden and hiddenLevels from then on; tell the trader. Not for the trader's hand drawings, indicator drawings or risk-reward drawings. dryRun=true shows what would change."
- **Inputs:** `{ tags?: string[] ≤ 200, filter?: { chartId?, instrument?, kind?, createdAfter?, createdBefore? }, visible?: bool | "inherit", priceMarker?: bool | "inherit", layer?: "behindBars" | "default" | "inherit", locked?: bool, onChart?: chartId, dryRun?: bool = false }`. Exactly one of `tags` or `filter`; at least one of `visible`, `priceMarker`, `layer`, `locked`; `"inherit"` needs `onChart` (not for `locked`). Defaults for every new agent drawing (owner, 2026-10-18): `layer` behindBars, `locked` true.
- **Output:** `{ updated: [{ tag, kind, display }], scope: "drawing"|"chart", appliedTo: null | { instrument, period, chartKey }, changed, clearedOverrides, affectedPlans: [{ planId, state, drawings, levelHidden }], affectedAlerts: [{ alertId, state, drawings, levelHidden }], dryRun }` (API.md §5.5). Idempotent: a repeat answers `changed: 0`. `affectedPlans` are the open plans and `affectedAlerts` the active alerts that use one of the drawings as a level; `levelHidden` is true when it is hidden where that plan or alert reads it (for a dry run: where it would be). Reads of such a plan or alert (`get_plan`, `list_plans`, `list_alerts`) carry `levelHidden: true` and `hiddenLevels: [{ drawing, path }]` only while a level is hidden.
- **Failures:** `INVALID_ARGUMENT` (nothing to change, `"inherit"` without `onChart`, a drawing that does not show on `onChart`), `DRAWING_NOT_FOUND`, `INDICATOR_DRAWING`, `UNSUPPORTED` (a hand drawing, a risk-reward drawing, `priceMarker` on anything but an hline, a `layer` NinjaTrader cannot apply; nothing is changed), `CHART_NOT_FOUND`, `LIMIT_EXCEEDED` (200), `TIMEOUT`.
- **In the AddOn since DC-3 (2026-10-15):** hide/show, per-chart overrides, `outlineOpacity` and the `hline` price marker are painted by the helper. **`layer: "behindBars"` answers `UNSUPPORTED` on the real bridge until probe P15 has verified a way** (D-070 item 4); the fake bridge accepts it, so a test against the fake does not prove the real chart.

## 4. Phase 3: control

### 4.1 Live chart changes

These change the running chart right away. **Each mechanism is unverified until probe T-050.** Where the probe failed,
the tool returns `UNSUPPORTED` with the probe id and the MCP description gets the suffix "(not available on this
NinjaTrader build)". The MCP server learns that from `GET /v1/status` → `features` (added by T-053).
The alert tools (§5b) get the same suffix while both `alertTick` and `alertBarClose` are false (the AddOn does not
serve alerts before T-093).

### 18 `set_indicator_parameter`
- **Desc:** "Change one parameter of an indicator on a chart, e.g. EMA Period to 21. Needs indicatorId and the indicator's exact name from get_chart (as expectName). The indicator recalculates, so values are briefly unavailable."
- **Inputs:** `{ chartId: string, indicatorId: string, expectName: string, parameter: string, value: number | boolean | string }`
- **Output:** the indicator's new state.
- **Failures:** `INDICATOR_NOT_FOUND`, `INDICATOR_CHANGED`, `INVALID_ARGUMENT` (unknown parameter, wrong type, out of range, not editable), `CHART_LOADING`, `UNSUPPORTED` (`details.probe` `P12`: the chart runs a strategy, T-061), `TIMEOUT`.

### 19 `set_indicator_visible`
- **Desc:** "Show or hide an indicator (e.g. turn the volume panel off). Hiding keeps its settings; it can be shown again."
- **Inputs:** `{ chartId, indicatorId, expectName, visible: boolean }`
- **Output / Failures:** as 18.

### 20 `set_chart_period`
- **Desc:** "Change a chart's bar period, e.g. '2 Minute' or '30 Second'. The chart reloads its data. Its tab must be the selected tab of its window."
- **Inputs:** `{ chartId: string, period: string /* "2 Minute" */ }` (parsed by the MCP server into `Period`; an unparseable string → `INVALID_ARGUMENT`)
- **Output:** the chart (API.md §5.2 chart object).
- **Failures:** `CHART_NOT_FOUND`, `HELPER_MISSING`, `CHART_NOT_VISIBLE` (`tabNotSelected`), `INVALID_ARGUMENT`, `UNSUPPORTED` (`details.probe` `P12`: the chart runs a strategy, T-061), `TIMEOUT`.

### 21 `list_chart_templates` / 22 `apply_chart_template`
- **Desc (21):** "Names of saved chart templates."
- **Desc (22):** "Load a saved chart template onto a chart. This replaces its indicators and style: confirm with the user first."
- **Inputs:** 21: none · 22: `{ chartId: string, name: string }`
- **Failures:** `TEMPLATE_NOT_FOUND`, `CHART_NOT_FOUND`, `UNSUPPORTED`, `TIMEOUT`.

### 4.2 Platform settings: queued

Tools > Options and Hot Keys live in NinjaTrader's own files, which it rewrites on exit (DESIGN §5). The agent can only
**propose**. The owner approves each change in the bridge window, and the `nt8bridge-apply` command-line tool applies it
with NinjaTrader closed, after a backup (RULE 4). Only keys on the owner's allow-list exist for the agent (T-055).

### 23 `list_platform_settings`
- **Desc:** "Platform settings (Tools > Options) and hot keys that you may propose changes to, with their current saved value. Other settings are not visible to you."
- **Inputs:** `{ kind?: "option" | "hotkey" }`
- **Output:** API.md §5.7 settings.
- **Failures:** `UNSUPPORTED` (the allow-list is not set up yet: message "The owner has not enabled any platform settings yet.").

### 24 `propose_setting_change`
- **Desc:** "Propose a change to a platform setting or hot key. It does NOT take effect now: the user approves it in the Agent Bridge window, and it is applied the next time NinjaTrader is closed and the apply tool is run. Tell the user exactly that."
- **Inputs:** `{ kind: "option" | "hotkey", key: string, value: string | number | boolean, reason: string ≤ 200 }`
- **Output:** the proposal.
- **Failures:** `SETTING_NOT_FOUND`, `SETTING_NOT_ALLOWED`, `INVALID_ARGUMENT`.

### 25 `list_setting_proposals`
- **Desc:** "Proposed platform setting changes and their status (proposed, approved, rejected, applied, failed, superseded)."
- **Inputs:** `{ status?: string }`
- **Output:** API.md §5.7 proposals.

## 5. Phase 4: plans, draft side only

The agent drafts. **The trader arms in the NinjaTrader window.** Schema and checks: `PLANS.md`.

### 26 `list_plan_adapters`
- **Desc:** "List the plan building blocks available on this PC: conditions (e.g. a trend break), bar selectors (e.g. the candle that fought the trend hardest), price sources and sizers, with their parameters. Setup-specific words like 'trend' or 'confirmed break' only exist if an adapter provides them. Never invent one."
- **Inputs:** none. **Output:** API.md §5.8 / PLANS.md §6.

### 27 `draft_plan`
- **Desc:** "Create or replace a conditional order plan. Normally it is a DRAFT: the trader reviews and Arms it in the NinjaTrader Agent Bridge window. Never arm on your own idea: if your tool list has arm_plan, use it only when the trader tells you to. ULTRA (D-060): when the trader's request is clear (direction, entry, stop), send ultra:true. If the trader's Ultra switch is on (bridge_status trade.ultra), the bridge arms it at once with no click and answers ultra.armed true: tell the trader in one line, e.g. 'ARMED (Ultra): long 1 MNQ, 30-second close above X, stop Y'. Otherwise ultra.reason says why and it stays a draft. Account: the one the trader names; else bridge_status trade.chartTraderAccount (the account in Chart Trader); else trade.defaultAccount; never guess. Size: trade.defaultQty (1) unless the trader says; a dollar risk sizes from the stop. ENTER NOW: trigger {condition:{now:true}} fires at market as soon as the plan is armed. Conditional example: trigger:{condition:{close:"above", level:30818}}. A stop is required: the one the trader named, or the trader's default stop when he names none (his instructions say which). ULTRA ONLY: with ultra:true and no stop from the trader, use stop {type:"distance", ticks:N}, N = trade.defaultStopUsd / (qty x point value) / tick size, rounded down (1 MNQ at $150: 300 ticks), sizing {mode:"risk", riskUsd:trade.defaultStopUsd} and maxRiskUsd the same; trade.defaultStopUsd is Ultra's default and is never used for anything else. A distance stop sits N ticks from the last price at the trigger. Returns the plan and any issues. The bridge records the chart the plan is written for (hostChart: that chart's instrument and period); if that chart's instrument or period changes before the trader arms, the Arm is refused (HOST_CHART_CHANGED): redraft. Fix every 'error' issue, then, if your tool list has arm_plan, arm it when the trader says so; otherwise he arms it in NinjaTrader. Show the user the plan in plain words: trigger, side, stop rule, risk, expected position, expiry. A level (trigger, stop price, move_stop to, scale_out at, after) can follow an indicator line on the host chart: {indicator, plot, params?, offsetTicks?}, name and plot copied from get_chart, read on the closed bar; e.g. a close above the EMA: {close:"above", level:{indicator:"EMA", plot:"EMA"}}. For a band (cloud), use all[] with one close per plot. To compare two lines on the same bar (a band turning bearish, an EMA above VWAP): {line:<level A>, below:<level B>} or {line:A, above:B}, price-panel lines only (a value at or below 0 cancels the plan); e.g. a short when price closes below the band AND the band has turned bearish: all:[{close:"below", level:A}, {close:"below", level:B}, {line:A, below:B}]. A line that cannot be read cancels the plan (LEVEL_MISSING): run check_plan first. A stop at the last pullback: {type:"bar_extreme", bar:{extreme_of_run:{close:"below", level:<the line>}, within:<bars to look back>}, extreme:"auto"} takes the lowest low (long) or highest high (short) from the start of the newest run of bars where that condition held up to the trigger bar; no whole run inside the window cancels the plan (STOP_UNRESOLVED). ONE APPROVAL PER TRADE (D-056): an entry plan may carry manage {rules:[...]} with those same rules plus scale_in {qty} (adds at market once; the one stop grows by what fills), each rule with after, where {bars_since_entry:n} counts host bars since the fill; the trader arms once and the management starts by itself when the entry fills. maxQty then caps the whole position, sizing.maxQty (risk mode) caps the entry order, maxRiskUsd caps each add. Example, long 1 then +2 after 1 bar, sell 1 after 2, out after 3: sizing {mode:"risk", riskUsd:120, maxQty:1}, maxQty 3, manage {rules:[{scale_in:{qty:2}, after:{bars_since_entry:1}}, {scale_out:{qty:1}, after:{bars_since_entry:2}}, {exit_all:{}, after:{bars_since_entry:3}}]}. To MANAGE an open position (move the stop, breakeven, trail it, scale out, exit all at a time) send intent "manage" with position {account, instrument} (or parentPlanId of a filled plan), expectedPosition {side, qty}, hostChartId (its bar closes drive the rules) and rules[] (move_stop {to}, breakeven {offsetTicks}, trail_stop {bar, extreme, offsetTicks, every}, scale_out {qty|fraction, at?}, exit_all {}), each with an optional after condition ({r: n} levels measure from the entry and first stop); it never loosens a stop. Example, cover half at 2R and trail the rest every 3 bars after 3R: rules [{scale_out:{fraction:0.5}, after:{touch:"at_or_above", level:{r:2}}}, {trail_stop:{bar:{extreme_of_last:3}, extreme:"auto", offsetTicks:1, every:3}, after:{touch:"at_or_above", level:{r:3}}}]."
- **Desc, observer profile (D-067):** "Create or replace a conditional order plan. Normally it is a DRAFT: the trader reviews and Arms it in the NinjaTrader Agent Bridge window, and you cannot arm it. Account: the one the trader names; else bridge_status trade.chartTraderAccount (the account in Chart Trader); else trade.defaultAccount; never guess. Size: trade.defaultQty (1) unless the trader says; a dollar risk sizes from the stop. ENTER NOW: trigger {condition:{now:true}} fires at market as soon as the plan is armed. Conditional example: trigger:{condition:{close:"above", level:30818}}. A stop is required: use the one the trader named, never invent one. A distance stop sits N ticks from the last price at the trigger. Returns the plan and any issues. The bridge records the chart the plan is written for (hostChart: that chart's instrument and period); if that chart's instrument or period changes before the trader arms, the Arm is refused (HOST_CHART_CHANGED): redraft. Fix every 'error' issue, then tell the user to review and arm it in NinjaTrader. Show the user the plan in plain words: trigger, side, stop rule, risk, expected position, expiry. A level (trigger, stop price, move_stop to, scale_out at, after) can follow an indicator line on the host chart: {indicator, plot, params?, offsetTicks?}, name and plot copied from get_chart, read on the closed bar; e.g. a close above the EMA: {close:"above", level:{indicator:"EMA", plot:"EMA"}}. For a band (cloud), use all[] with one close per plot. To compare two lines on the same bar (a band turning bearish, an EMA above VWAP): {line:<level A>, below:<level B>} or {line:A, above:B}, price-panel lines only (a value at or below 0 cancels the plan); e.g. a short when price closes below the band AND the band has turned bearish: all:[{close:"below", level:A}, {close:"below", level:B}, {line:A, below:B}]. A line that cannot be read cancels the plan (LEVEL_MISSING): run check_plan first. A stop at the last pullback: {type:"bar_extreme", bar:{extreme_of_run:{close:"below", level:<the line>}, within:<bars to look back>}, extreme:"auto"} takes the lowest low (long) or highest high (short) from the start of the newest run of bars where that condition held up to the trigger bar; no whole run inside the window cancels the plan (STOP_UNRESOLVED). ONE APPROVAL PER TRADE (D-056): an entry plan may carry manage {rules:[...]} with those same rules plus scale_in {qty} (adds at market once; the one stop grows by what fills), each rule with after, where {bars_since_entry:n} counts host bars since the fill; the trader arms once and the management starts by itself when the entry fills. maxQty then caps the whole position, sizing.maxQty (risk mode) caps the entry order, maxRiskUsd caps each add. Example, long 1 then +2 after 1 bar, sell 1 after 2, out after 3: sizing {mode:"risk", riskUsd:120, maxQty:1}, maxQty 3, manage {rules:[{scale_in:{qty:2}, after:{bars_since_entry:1}}, {scale_out:{qty:1}, after:{bars_since_entry:2}}, {exit_all:{}, after:{bars_since_entry:3}}]}. To MANAGE an open position (move the stop, breakeven, trail it, scale out, exit all at a time) send intent "manage" with position {account, instrument} (or parentPlanId of a filled plan), expectedPosition {side, qty}, hostChartId (its bar closes drive the rules) and rules[] (move_stop {to}, breakeven {offsetTicks}, trail_stop {bar, extreme, offsetTicks, every}, scale_out {qty|fraction, at?}, exit_all {}), each with an optional after condition ({r: n} levels measure from the entry and first stop); it never loosens a stop. Example, cover half at 2R and trail the rest every 3 bars after 3R: rules [{scale_out:{fraction:0.5}, after:{touch:"at_or_above", level:{r:2}}}, {trail_stop:{bar:{extreme_of_last:3}, extreme:"auto", offsetTicks:1, every:3}, after:{touch:"at_or_above", level:{r:3}}}]."
- **Observer variant (D-067):** the `observer` profile registers `draft_plan` with **no `ultra` field** (the schema is strict, so `ultra:true` is refused as an unknown key); without that a draft could be armed by Ultra. Everything else is the same. Drafts still raise the pop-up and Kaze's "new plan" bubble unless the trader switched those off.
- **Inputs:** `{ planId?: string, baseRevision?: int, plan: PlanDraft }`. With `planId` it replaces that draft (`baseRevision` required); without, it creates one. `PlanDraft` is PLANS.md §2, and the same zod schema checks it in the MCP server before sending.
- **Output:** `{ plan, issues }`.
- **Failures:** `INVALID_ARGUMENT` (schema: `details.issues` with the PLANS.md §5.1 codes and paths, and nothing is sent), `PLAN_NOT_EDITABLE`, `REVISION_MISMATCH`, `LIMIT_EXCEEDED`, `PLAN_NOT_FOUND`.

### 28 `check_plan`
- **Desc:** "Dry-run a plan against the market right now: which checks would pass or fail, the stop price and quantity it would use if it triggered now. For a management plan: whether it could be armed now (position and stops) and what its rules would do on the last closed bar ("would move the stop to ..."). Sends nothing to the market."
- **Inputs:** `{ planId?: string, plan?: PlanDraft }`: exactly one.
- **Output:** `CheckResult` (PLANS.md §5.3).
- **Failures:** `PLAN_NOT_FOUND`, `HELPER_MISSING`, `CHART_LOADING`, `INVALID_ARGUMENT`.

### 29 `list_plans` / 30 `get_plan`
- **Desc (29):** "List plans and their state (draft, armed, held, triggered, filled, cancelled, expired, failed, disarmed, completed). A management plan ends completed when the position is flat. Each plan carries hostChart (the chart it was written for) and timing (drafted, armed, trigger bar close, fired, filled, stop accepted; null until it happens)."
- **Desc (30):** "One plan with its full history of state changes and reasons. A management plan also lists actions[]: each stop move, scale-out or exit it made (or, in dry run, would have made). Every plan carries hostChart, the chart it was written for, and timing: when it was drafted, armed, its trigger bar closed, the engine fired, its entry filled and its stop was accepted (null until it happens; on a Playback account armed, bar close and fired are replay time, the others real time)."
- **Inputs:** 29 `{ state?: string[] }` · 30 `{ planId: string }`

### 31 `discard_draft`
- **Desc:** "Delete a plan that is still a draft. To stop an ARMED plan use disarm_plan."
- **Inputs:** `{ planId: string }` · **Failures:** `PLAN_NOT_FOUND`, `PLAN_NOT_EDITABLE`.

### 32 `disarm_plan` (D-040)
- **Desc:** "Disarm an ARMED (or held) plan when the user asks, e.g. 'disarm that plan'. One call, no confirmation code (D-040). The plan will not enter. It never closes positions or cancels orders. A plan that already triggered, a draft, or a finished plan answers PLAN_NOT_EDITABLE and nothing changes. Only the user can arm a plan again, in NinjaTrader."
- **Inputs:** `{ planId: string }` · **Output:** `{ plan }` (state `disarmed`, reason `DISARMED_BY_AGENT`)
- **Failures:** `PLAN_NOT_FOUND`, `PLAN_NOT_EDITABLE` (not armed or held, e.g. it already triggered).
- **Why one step (D-040):** the trader is already asking in chat; a second confirmation adds nothing. Disarming can make you miss a trade; it can never open one.

## 5b. Price alerts (approved 2026-09-28, D-035)

Design: DESIGN.md §8. Wire: API.md §5.9. An alert makes NinjaTrader play a sound and write a line in its Alerts log; it
never touches an order or a plan (D-001). Built by T-091..T-093; `create_price_alert` and `remove_alert` go on the
mutating allow-list of the forbidden-tools test.

### 34 `create_price_alert`
- **Desc:** "Create a price alert the trader asked for, e.g. 'tell me when MNQ crosses 20150'. When price crosses the level, NinjaTrader plays a sound and writes the alert in its Alerts log. Give either level (a fixed price) or levelFrom (a line that moves or changes each session: 'when price reaches the VWAP', 'if a 5-minute candle closes above the EMA', R1, prior close, a fib level): call get_chart first and copy the indicator's name and plot exactly (e.g. indicator 'VWAP', plot 'PlotVWAP'; add params like {Period: 21} if two have the same name), or use a drawing tag with edge, or a fib drawing with fibLevel as labelled (61.8). A line that jumps (a new session, a moved drawing) does not count as reached; with on='barClose' the candle's close is compared with the line on that candle. on='tick' watches every trade; on='barClose' with a period (e.g. '1 Minute') watches only closed bars, for 'if a 1-minute candle closes below 20100'. Set popup=true only when the trader asks for a pop-up: a window then opens in NinjaTrader and stays until they click OK. It fires once. It expires at the next 16:00 New York session cutoff unless you set expiresAt (at most 7 days ahead). It never places, changes or cancels orders. Only create alerts the trader asked for. You are not woken when it fires: to wait for it, call get_events with types ['alert.triggered']. If notes has PRICE_ALREADY_ABOVE or PRICE_ALREADY_BELOW, tell the trader price is already past the level and the alert waits for a new cross. If notes has NO_PRICE_SOURCE, ask the trader to open a chart of that instrument (and period) with the Agent Bridge Helper."
- **Inputs:** `{ instrument: string, condition: "crossAbove" | "crossBelow" | "cross", level?: number, levelFrom?: { chartId, indicator, plot, params? } | { chartId, drawing, edge } | { chartId, drawing, fibLevel } /* D-046, exactly one of level/levelFrom */, on?: "tick" | "barClose" = "tick", period?: string /* "1 Minute", required with barClose */, message?: string ≤ 120, sound?: boolean = true, popup?: boolean = false /* D-045 */, expiresAt?: Time }`. `period` is parsed by the MCP server into `Period`, as in `set_chart_period`.
- **Output:** `{ alert, notes }` (API.md §5.9).
- **Failures:** `INVALID_ARGUMENT` (level ≤ 0, barClose without period or tick with one, expiresAt in the past or more than 7 days ahead), `INSTRUMENT_NOT_FOUND`, `LIMIT_EXCEEDED` (100 active), `UNSUPPORTED` (that `on` has no mechanism on this NinjaTrader build, probe T-090).

### 35 `list_alerts`
- **Desc:** "List price alerts: the active ones, or with state='all' also those that fired, were removed or expired in the last 24 hours. watching=false means it cannot fire right now; notWatchingReason says why (NO_PRICE_SOURCE: no chart feeds it; for a levelFrom alert e.g. INDICATOR_NOT_FOUND or HELPER_MISSING: the line's chart or indicator is gone). levelFrom alerts show the line's latest value in level. late=true means it fired on the first price after NinjaTrader restarted."
- **Inputs:** `{ state?: "active" | "all" = "active" }`
- **Output:** API.md §5.9 `alerts[]`.

### 36 `remove_alert`
- **Desc:** "Remove an active price alert so it will not fire. An alert that already fired, expired or was removed is returned unchanged."
- **Inputs:** `{ alertId: string }`
- **Output:** `{ alert }`.
- **Failures:** `ALERT_NOT_FOUND`.

### 36b `create_condition_alert` (D-047)
- **Desc:** "Create a pattern alert the trader asked for: NinjaTrader notifies (sound, Alerts log, optional pop-up) when a condition is true on a closed candle of a chart. It never places, changes or cancels orders. 'when' uses the plan condition language: {close: 'above'|'below', level}, {touch: 'at_or_above'|'at_or_below', level}, {reject: 'from_above'|'from_below', level} (the candle reached the level and closed back: a failed break), {sequence: [step1, step2], within: 1-20} (step 2 on the candle that closes, step 1 on one of the 'within' candles before it), {all|any: [...]}, {not: ...}, {time: {from, to}}, {adapter: 'name.item', params}. A level is a number, {indicator, plot, params?} (copy the name and plot from get_chart), {drawing, edge}, {adapter}, or inside step 2 {stepBar: 'high'|'low'|'open'|'close'} = that value of the step-1 candle. Examples: 5m close above VWAP: {close: 'above', level: {indicator: 'VWAP', plot: 'PlotVWAP'}}. Failed break then continuation (uptrend): {sequence: [{reject: 'from_above', level: {indicator: 'EMA', plot: 'EMA'}}, {close: 'above', level: {stepBar: 'high'}}], within: 3}. It fires once, only on candles that close after it was created, and expires at the next 16:00 New York cutoff unless you set expiresAt. If an indicator or drawing is missing later, it shows watching=false with the reason instead of firing."
- **Inputs:** `{ instrument: string, chartId: string, when: Condition /* PLANS.md §3.1 plus reject, sequence, indicator and stepBar levels (D-047) */, message?: string ≤ 120, sound?: boolean = true, popup?: boolean = false, expiresAt?: Time }`.
- **Output:** `{ alert }` (a condition alert, API.md §5.9).
- **Failures:** `INVALID_ARGUMENT` (the field path inside `when`, e.g. `when.sequence[1].level`), `CHART_NOT_FOUND`, `HELPER_MISSING`, `INDICATOR_NOT_FOUND` (with what is on the chart), `DRAWING_NOT_FOUND`, `INSTRUMENT_NOT_FOUND`, `LIMIT_EXCEEDED`, `UNSUPPORTED`.

## 5c. Controls: switching the agent or the plans off (D-039)

Design: DESIGN.md §9.1. Wire: API.md §5.10. The agent can only switch things **off**; only the trader's click in the
bridge window (Agent Bridge > Controls) switches them on. Both tools are on the mutating allow-list of the
forbidden-tools test. While the Agent is off, every tool but `bridge_status` answers `AGENT_PAUSED`, and the MCP server
hides the other tools (it sends `tools/list_changed`); a `bridge_status` call that shows `switches.agent: true` shows them
again. *Unverified:* whether each MCP client re-reads the tool list on that notification.

### 37 `pause_agent`
- **Desc:** "Switch the agent off when the trader asks (e.g. 'pause', 'stop the agent'). This also switches Plans off: every armed plan is disarmed. Afterwards every tool but bridge_status answers AGENT_PAUSED, and only the trader can switch the agent on again, in the NinjaTrader window (Agent Bridge > Controls). It never closes positions or cancels orders."
- **Inputs:** `{}` · **Output:** `{ switches, disarmed }` · **Failures:** none of its own.

### 38 `disarm_all_plans`
- **Desc:** "Switch Plans off when the trader asks (e.g. 'disarm everything'): every armed or held plan on every account is disarmed, and none can be armed until the trader switches Plans on again in the NinjaTrader window (Agent Bridge > Controls). Plans that already triggered keep their stop. It never closes positions or cancels orders. Reading, drawing, drafting and alerts keep working."
- **Inputs:** `{}` · **Output:** `{ switches, disarmed }` · **Failures:** none of its own.

### 38b `ultra_off` (D-060)
- **Desc:** "Switch Ultra off when the trader asks (e.g. 'turn Ultra off'): plans you draft go back to waiting for the trader's Approve. Only the trader switches Ultra on, in the NinjaTrader window (Agent Bridge > Settings). It does not disarm a plan that is already armed, close positions or cancel orders."
- **Inputs:** `{}`
- **Output:** `{ ultra: false, wasOn }`.

## 5d. Agent execution tools (D-062 to D-069, implemented)

Spec: `design/AGENT-EXECUTION-SPEC.md` rev 2. Wire: API.md §5.11. The nine execution tools exist **only in the `trader` profile**; `get_action_result` and `send_notice` are in
`trader` and `observer` (not in `standard`: the default profile stays exactly as it was). The tools and their C# routes are implemented; real order behavior remains unverified by this documentation task.
Every tool acts only on the trader's explicit instruction ("never on your own idea"), works on every account (D-063), and uses the outcome contract of API.md §5.11. The eight request-id execution calls and `get_action_result` return `ActionResult`;
`reject_draft` returns `{ plan }` and `send_notice` returns its display result. `requestId` is
supplied by the agent (`^[A-Za-z0-9._:-]{8,64}$`), one new id per instruction; a retry of the same instruction reuses it. `isError` is true for the states `rejected` and `unknown` and
false for `requested`, `accepted`, `pending` and `completed`; the full `ActionResult` is in the text either way. The MCP client timeout for each tool is its wait budget plus 4 s.
Annotations (destructive, idempotent), as in the §0 table (`get_action_result` is a read tool): `arm_plan` (true, false), `reject_draft` (true, true), `enter_position` (true, false),
`scale_in_position` (true, false), `scale_out_position` (true, false), `close_position` (true, false), `flatten_account` (true, false), `cancel_order` (true, false),
`move_stop` (true, false), `get_action_result` (read-only), `send_notice` (false, true). Kaze's lines are in `shared/vectors/avatar/tool-phrases.json` and `AvatarPhrases.cs`; tests check tool descriptions, profiles and phrase coverage.

**Triggered-plan refusal (`MANAGER_BUSY`).** While an entry plan is `triggered`, its entry and stop are in flight.
`scale_in_position`, `scale_out_position`, `close_position`, `flatten_account` and `move_stop` refuse for that position/account;
`cancel_order` refuses cancellation of that plan's stop. Wait for the plan to end and reread its state and orders.
Armed bridge management plans also guard their own managed position and stop. External strategies do not create this refusal.
Source: `TradeGate.TouchesPlanOrders`, `TradeHandler.ManagerOf`, `PlansHandler.TriggeredPlanOn`, checked 2026-10-03.
The daily-loss backstop's interaction with a triggered plan remains a Playback probe in `PENDING-TESTS.md` §4c.

### 39 `arm_plan`
- **Desc:** "Arm a draft plan when the trader tells you to (e.g. 'arm it', 'approve p_0052'). Send the account, planId, revision and hash from draft_plan and a new requestId. The bridge runs the same checks as the trader's Approve click. A changed revision is refused. On a held plan it is the trader's Continue. Say 'armed' only when the answer says so; nothing is filled yet. Never arm on your own idea."
- **Inputs:** `{ requestId, account, planId, revision: int ≥ 1, hash: 12 hex }`. Kaze: "Arming a plan at your request." / "Plan armed at your request."
- **Output:** `ActionResult` (`refs.planId`; `completed` = the plan is `armed`). **Failures:** `AGENT_PAUSED`, `PLAN_NOT_FOUND`, `PLAN_NOT_EDITABLE`, `REVISION_MISMATCH`, `ACCOUNT_MISMATCH`, `PLANS_OFF`, `DAILY_LOSS_LIMIT`, the plan's arm checks (A1 to A13), `REQUEST_ID_REUSED`.

### 40 `reject_draft`
- **Desc:** "Reject a draft plan when the trader says so (e.g. 'reject that one'). The draft ends as cancelled and is archived. To stop an ARMED plan use disarm_plan; to remove a draft without a record use discard_draft."
- **Inputs:** `{ planId }` (no `requestId`: state-based, naturally idempotent). Kaze: "Rejecting a draft plan." / "Draft plan rejected."
- **Output:** `{ plan }` (state `cancelled`, reason `REJECTED_BY_AGENT`). **Failures:** `PLAN_NOT_FOUND`, `PLAN_NOT_EDITABLE`.

### 41 `enter_position`
- **Desc:** "Open a position now, on the trader's explicit instruction. You must send the stop (a price he named, ticks, a dollar amount or a plan stop rule) and the size (a quantity, or a dollar risk only when he asked for risk sizing). If the trader names no size, send qty = bridge_status trade.defaultQty. If he names no stop, send his default stop from your instructions. Never ask for either. One new requestId per instruction. The answer is a state: accepted and pending mean sent, not filled; completed means filled with the stop working. Report the state in the trader's words."
- **Inputs:** `{ requestId, account, instrument, hostChartId, side: "long"|"short", qty?: int 1..1000, riskUsd?: number > 0 /* exactly one of qty, riskUsd */, stop: { type: "price", price } | { type: "ticks", ticks } | { type: "usd", usd } | { type: "rule", rule: StopRule }, maxRiskUsd?: number > 0 }`. Kaze: "Sending your entry." / "Entry sent. Checking the fill."
- **Output:** `ActionResult` (`refs.planId`, `refs.orderIds`, `fill`, `stop`; `completed` = filled and the stop Accepted or Working; a partial fill after 5 s is `completed` with `fill.partial: true`). **Failures:** the gate (API.md §5.11), `QTY_ABOVE_CEILING`, `SETUP_OVERSIZED`, the plan's arm and trigger checks, `INVALID_ARGUMENT` (both or neither of `qty` and `riskUsd`).
- **Stop policy (D-065):** the stop is required and comes from the caller; the bridge has no default stop for this tool. `trade.defaultStopUsd` is Ultra's default and is never read here. A `usd` stop works with either size input (`TradeRequests.ParseEnter`, `EnterNow.UsdStopTicks`).
  With `qty`, ticks = floor(usd / (qty × pointValue × tickSize)); with `riskUsd`, ticks = floor(usd / (pointValue × tickSize)).
  Both have a minimum of one tick. In the risk-sized case the dollar stop gives one contract's distance; `riskUsd` sizes the quantity separately.

### 42 `scale_in_position`
- **Desc:** "Add to the trader's open position now, when he tells you to (e.g. 'add one'). Send the account, instrument, qty, expectedPosition and expectedStopPrice you just read from get_positions and get_orders, and a new requestId. The bridge adds at market, then grows the one working stop to the whole position; if the stop cannot grow it closes the added contracts. The answer is a state: accepted and pending mean sent, not filled; completed means filled with the stop covering all. Never on your own idea."
- **Inputs:** `{ requestId, account, instrument, qty, expectedPosition: { side, qty }, expectedStopPrice }`. Kaze: "Adding to your position." / "Add sent. Checking the fill."
- **Output:** `ActionResult` (`fill`, `stop`). **Failures:** the gate, `POSITION_MISMATCH`, `STOP_MISSING`, `STOP_AMBIGUOUS`, `STOP_CHANGED`, `QTY_ABOVE_CEILING` (position + qty), `MANAGER_BUSY`.

### 43 `scale_out_position`
- **Desc:** "Take some contracts off the trader's open position now, when he tells you to (e.g. 'cover one'). Send the account, instrument, qty (less than the position), expectedPosition and a new requestId. The bridge resizes the stop to the rest first, then exits at market. To close everything use close_position. The answer is a state: accepted and pending mean sent, not filled; completed means filled with the stop covering the rest. Never on your own idea."
- **Inputs:** `{ requestId, account, instrument, qty, expectedPosition }`. Kaze: "Taking some off your position." / "Partial exit sent. Checking it."
- **Output:** `ActionResult` (`fill`, `stop`). **Failures:** the gate, `POSITION_MISMATCH`, `NO_POSITION`, `MANAGER_BUSY`, `INVALID_ARGUMENT` (qty not below the position).

### 44 `close_position`
- **Desc:** "Close the trader's position now (all of it, or qty contracts), when he tells you to. Send the account, instrument, expectedPosition and a new requestId; leave qty out to close it all. Closing all also cancels every working order of that instrument, whoever placed it, and it never reverses. The answer is a state: accepted and pending mean sent, not done; completed means flat (or reduced by qty). Never on your own idea. To remove one order use cancel_order; to stop an armed plan use disarm_plan."
- **Inputs:** `{ requestId, account, instrument, qty?, expectedPosition }`. Kaze: "Closing your position." / "Close sent. Checking it."
- **Output:** `ActionResult` (`fill`, `before`, `after`, `cancelledOrders`). **Failures:** the gate, `POSITION_MISMATCH`, `NO_POSITION`, `MANAGER_BUSY`.

### 45 `flatten_account`
- **Desc:** "Close everything on an account now, when the trader tells you to (e.g. 'flatten'): every working order cancelled, every position closed and every armed or held plan of that account disarmed. Send the account, a new requestId, and instruments only if he named some. The answer is a state: accepted and pending mean sent, not done; completed means no position and no working order remains. Never on your own idea."
- **Inputs:** `{ requestId, account, instruments?: string[] ≥ 1 }`. Kaze: "Closing everything on the account." / "Close sent for the whole account."
- **Output:** `ActionResult` (`cancelledOrders`, `plansDisarmed`). Allowed on an account whose daily-loss guard blocked it. **Failures:** the gate, `MANAGER_BUSY`.

### 46 `cancel_order`
- **Desc:** "Cancel one working order when the trader tells you to. Send the account, the orderId from get_orders (and expectName, the order's name, to be safe) and a new requestId. An order that is already finished answers ORDER_NOT_WORKING. Cancelling the last protective stop of an open position leaves it unprotected: the answer then carries the warning UNPROTECTED. Never on your own idea. To stop an armed plan use disarm_plan."
- **Inputs:** `{ requestId, account, orderId, expectName? }`. Kaze: "Cancelling an order." / "Cancel sent. Checking it."
- **Output:** `ActionResult` (order state; `completed` = `Cancelled`). **Failures:** the gate, `ORDER_NOT_FOUND`, `ORDER_NOT_WORKING`, `ACCOUNT_MISMATCH`, `MANAGER_BUSY`.

### 47 `move_stop`
- **Desc:** "Move the stop of the trader's open position now, when he tells you to (e.g. 'move my stop to 20100', 'breakeven'). Send the account, instrument, expectedPosition, the new price (or breakeven with offsetTicks), expectedStopPrice from get_orders, and a new requestId. A move toward price is a tighten. A move away is a loosen and is refused unless the trader said loosen, widen or give it room and you send allowLoosen: true. With no stop at all, createIfMissing: true places one for the whole position. The answer is a state: completed means the stop works at the new price. Never on your own idea."
- **Inputs:** `{ requestId, account, instrument, expectedPosition, to: { price } | { breakeven: true, offsetTicks?: 0..100 }, expectedStopPrice?, orderId?, allowLoosen?, createIfMissing? }`. Kaze: "Moving your stop." / "Stop change sent. Checking it."
- **Output:** `ActionResult` (`before.stopPrice`, `after.stopPrice`, `direction`: `tighten` | `loosen` | `same` | `created`; warning `STOP_LOOSENED`). **Failures:** the gate, `POSITION_MISMATCH`, `STOP_MISSING`, `STOP_AMBIGUOUS`, `STOP_CHANGED`, `STOP_WRONG_SIDE`, `STOP_TOO_CLOSE`, `WOULD_LOOSEN_STOP`, `MANAGER_BUSY`.

### 48 `get_action_result`
- **Desc:** "Read what happened to an earlier execution call, by its requestId. Use it after a timeout, a pending or unknown answer, or before reporting. Then read positions and orders to confirm."
- **Inputs:** `{ requestId }`. Kaze: "Checking what happened." / "Result checked."
- **Output:** `ActionResult`. **Failures:** `REQUEST_NOT_FOUND`.

### 49 `send_notice`
- **Desc:** "Show the trader one short plain-text note in Kaze's bubble. Silent: no sound, no pop-up. At most 48 characters, no ids, no tool names, no underscores. Not for orders or questions."
- **Inputs:** `{ text: string 1..48 }`. Kaze: "Leaving you a quiet note." / "Note left for you."
- **Output:** `{ shown, surfaces, expiresInMs }`. Same text rules as Kaze's lines (T-138: a capital first, a full stop last, no acronyms, no technical words), so level names such as VWAP must be spelled out. **Failures:** `INVALID_ARGUMENT`, `LIMIT_EXCEEDED` (6 a minute).

## 6. Use case → tools

| Use case (`design/ideas/use-cases.md`) | Tools | Covered? |
|---|---|---|
| 1 Draw the zones (5m S/R), then move, delete, restyle; "clean up my chart" | `list_charts` → `get_bars(chartId)` → `draw_zone`×n; `update_drawing(moveTicks)`; `delete_drawings(filter createdAfter/Before, dryRun)`; `update_drawing(style)`; `get_instrument` for ticks; clean-up: `list_drawings` → `delete_drawings(owner agent_and_user, dryRun)` → ask → confirm | **Yes** (D-014). Probe T-042: drawing from the helper, redraw after reload, and telling hand drawings from indicator drawings. |
| 2 Read the picture: 1m, 2m, 5m, trend cloud, day levels | `list_charts` → `get_chart` → `get_bars` + `get_indicator_values` per chart; `screenshot_chart` to confirm | **Yes, if** each timeframe is open as a chart with the helper. The trend cloud and day levels are read as values of the owner's indicators on the chart. `get_bars(instrument, period)` is the fallback without a chart (not "the number on the screen"). |
| 3 Change settings by talking: EMA 21, 2-minute, volume off | `get_chart` → `set_indicator_parameter`; `set_chart_period`; `set_indicator_visible` | **Designed. Unverified mechanisms** (probe T-050). Each may end as `UNSUPPORTED`. |
| 4 Platform settings: Options, Hot Keys (Ctrl+H) | `list_platform_settings` → `propose_setting_change` → owner approves in window → `nt8bridge-apply` with NT closed | **Partly.** Only allow-listed keys (T-055, `BLOCKED: owner`). Applying is a human step by design. Which settings could change live instead: probe T-054 (Q4). |
| 5 My state: open risk, working orders, where is my stop | `get_open_risk`, `get_orders`, `get_positions`, `list_accounts` | **Yes.** |
| 6 "Watch it while I make a sandwich" | `list_plan_adapters` → `draft_plan` → `check_plan` → trader arms in NT; `get_plan` / `get_events(plan.changed)` for status | **Structure yes.** "Trend" and "confirmed break" need the owner's adapter (deferred by owner, T-082). |
| 7 Stop from a candle not formed yet | `draft_plan` with `stop.type = "bar_extreme"` and an adapter bar selector (PLANS.md §3.4, example B) | **Structure yes.** The selector's definition is the owner's adapter. |
| 8 Scale in / scale out | `draft_plan` with `intent: "scale_in"` / `"manage"` (scale-out, stop moves, trailing) and `expectedPosition` | **Scale-in yes.** Scale-out and stop management: per-scenario rules the trader arms (D-018). The building blocks are a design draft (PLANS.md §9, T-081). |
| Price alerts (owner, 2026-09-28): "tell me when MNQ crosses 20150", "alert me if a 1-minute candle closes below 20100" | `get_instrument` → `create_price_alert`; `list_alerts`; `remove_alert`; `get_events(types alert.triggered)` to wait | **Designed, approved (D-035).** `barClose` uses the verified bar-close path; `tick` needs probe T-090. |

**Not covered, on purpose or still open:**
- Adding or removing indicators on a chart. Not in the use cases. Hiding covers "turn off". Could come later.
- Notifications to the phone use the optional D-072 [Telegram sidecar](../docs/TELEGRAM.md); the bridge's existing
  local alerts and D-006 behavior remain unchanged.
- Arming, cancelling orders, closing, flattening and moving stops require the trader's explicit instruction and the `trader` profile (§5d).
- Remote MCP clients (HTTPS). Out of scope (DESIGN Q5). Local stdio only.
