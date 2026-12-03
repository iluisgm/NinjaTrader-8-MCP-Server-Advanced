# Changelog

One version covers the whole product: the NinjaTrader AddOn, the core and the MCP server (`VERSION`, checked by
`node scripts/version.mjs check` in CI). The bridge wire API has its own version (`apiVersion`, API.md §3). It changes
major only on a breaking change, and the MCP server refuses a bridge with a different API major.

Every 0.x release is a pre-release. Account kind does not gate orders (D-063); the trader chooses the account for testing. How to cut a release:
`docs/RELEASING.md`.

## [Unreleased]

- Zone size text (design/ideas/zone-size-labels.md, owner 2026-11-24): every open-ended agent zone now shows
  `{label} · ${height × point value} · {height} puntos` (one contract, e.g. `ON low · $80.00 · 40 puntos` on MNQ), painted by
  the helper's `OnRender` and pinned to the right edge of the price panel, so it no longer scrolls off with the bars like a
  time-anchored `draw_tool text`. It is recomputed from the zone on every paint, so a move updates it and a delete removes it.
  Default on, no new field or MCP change. Skipped in the hit-test pass. Placement (`ZoneSizeText.LabelY`, in core so it
  installs live) keeps the top 28 px free for chart buttons: a zone running off the top of the screen gets its text at
  its visible bottom. First version seen running 2026-11-24; the placement fix is type-checked and unit-tested, not run.
- MCP server dependencies: zod 4.6.5 -> 4.6.7 and `npm audit fix` on the lockfile (body-parser, hono, @hono/node-server, qs, fast-uri, ip-address). Clears the 7 production advisories that failed CI's `npm audit --omit=dev --audit-level=high`. Node-only, no AddOn change.
- Telegram Claude chat: fix every real call failing with "Claude Code stopped without a valid result". The JSON Schema given to `claude --json-schema` carried zod's `$schema: https://json-schema.org/draft/2020-12/schema`, which the real Claude Code CLI (2.1.x) cannot resolve; the key is now dropped. The test fake CLI now rejects the same input, so the regression is guarded. Node-only, no AddOn change. Tested against the real CLI by hand (one call, exit 0).
- Telegram notifier in managed mode (started by the window) uses the normal 25 s event long poll instead of a 1 s wait: about 2-3 idle requests a minute instead of 60 (no more Activity/bridge-log flood). A managed stop abandons the in-flight poll at once and exits within 0.5 s after cleanup. Node-only, no AddOn change. Type-checked and unit/contract-tested, not run in NinjaTrader.
- Complete Telegram tab (D-073): inline token/code setup and test-before-save, Node-validated settings,
  phone override display/clear, doctor, audience/privacy controls, acknowledged read-only Claude enable and usage.
  Window-first guide ships in releases. Default OFF; no new MCP tool/route or dependency. Type-checked, not run;
  owner installation, process/MCP coexistence and all real Telegram/Claude acceptance probes remain pending.

- Telegram window runtime (D-073): optional AddOn-owned hidden process, basic Telegram tab, bounded supervision/stop,
  program discovery and safe source/release installer hints. Type-checked, not run; install only with the complete window stage.

- Telegram window foundation (D-073): machine-mode setup/settings and a managed child mode with stdin shutdown,
  explicit private status, permanent-error exit codes and shared protocol fixtures. Existing terminal commands remain.
  No window, installation or real-service acceptance is implied by this foundation.

Planned as 0.4.0 (not tagged; release steps in `docs/RELEASING.md`). Plan orders starts in dry mode.
The legacy Sim label enables sending on the named account, without an account-kind gate.

- Telegram Phase 4 (D-072): opt-in read-only Claude subscription chat through the installed native CLI, with no built-in
  tools/API-key fallback, host-enforced observer reads, bounded context/rounds/time, mention/reply gating, and durable
  daily token/monthly cost-equivalent reservations. Includes `/ai on|off|reset|usage`. Type-checked, not run; P-TG6 pending.

- Telegram Phase 3 (D-072): fixed read/local phone commands, screenshot requests and one-use confirmation buttons for
  disarm/disarm-all/pause. Exact user/chat/topic gating, stale update rejection, durable offsets and uncertain-outcome
  reconciliation prevent automatic mutation replay. No order/arming/Agent-on command. Type-checked, not run.

- Telegram Phase 2 (D-072): fill text is followed by a validated chart PNG, with current plan/chart matching,
  partial-fill timing, instrument throttling, bounded capture workers/image storage, and paced document fallback.
  Group pictures honor the configured setting; failures preserve text. Type-checked, not run; owner probes pending.

- Telegram Phase 0b (D-072): the AddOn accepts `action.changed` in the events `types` filter, matching the
  existing MCP schema and fake. A source-parity test prevents that accepted-type mismatch from returning.
  No event payload or trading behavior changes. Type-checked, not run in NinjaTrader.

- Telegram Phase 1 (D-072): optional separate text notifier with private/group/topic setup, doctor checks,
  strict private config/state, process exclusion, bounded queues, group pacing and bridge restart/pause recovery.
  Includes an owner-run launcher and optional per-user logon task. No new dependency, MCP tool or C# change.
  Photos, runtime phone commands and AI chat remain in later phases. Type-checked, not run; owner probes pending.

- Telegram Phase 0 (D-072): order reads and fill/order-change events now label existing plan order names
  `AB:p_<digits>:E/S/X/A` as `origin: plan:<planId>`. ATM stop/target labels are preserved; direct-action
  `AB:t_<digits>:…` names stay `unknown`. Core and fake share a test-case table. Type-checked, not run in NinjaTrader.

### Drawing controls (D-070)

- New tool `set_drawing_display` (`standard` 41 tools, `trader` 52): hide or show the agent's own drawings without deleting
  them, on all charts or one chart (override keyed by instrument and period), and the price label of a horizontal line.
  A hidden drawing still counts as a level for plans and alerts: `affectedPlans`, `affectedAlerts`, and `levelHidden` /
  `hiddenLevels` on plan and alert reads say so.
- `style.outlineOpacity` (0-100): border opacity independent of the fill; 8-digit colours are still refused.
- `layer: "behindBars"` is refused (`UNSUPPORTED`) until probe P15 verifies a way. `drawings.json` is version 2; a
  version 1 file is copied once to `drawings.pre-display.json`; a build before D-070 cannot read version 2.
- New route `POST /v1/drawings/display` (52 routes). Run in NinjaTrader on 2026-10-15 (PENDING-TESTS 4a): seen by
  screenshot, answer or (the price-axis label) the trader's own screen. `behindBars` stays refused.
- Fix: a full-width zone's border width, dash and opacity are now applied (its border is the Region Highlight's
  `OutlineStroke`; the old code styled a line that is drawn only while the zone is selected).

### Drawings behind the candles, locked by default; skipped adds recorded (D-071, 2026-10-18)

- Probes P15 and P16 (run by the owner, NinjaTrader 8.1.8.3): `ZOrderType = AlwaysDrawnFirst` puts an agent drawing under the candles, and
  `IsLocked = false` makes it draggable. `layer: "behindBars"` now works and is the default for every new agent drawing; `locked`
  (new, `set_drawing_display`, the drawing's own value, default `true`) keeps the mouse from moving it. A drawing he unlocks and moves keeps
  its new place: the AddOn reads the live anchors (and a lock toggled by right-click) into the store before every repaint, list, patch and
  display change. Drawings written before this build keep an explicit `layer: "default"`.
- Management plans: a `scale_in` rule no longer needs `maxRiskUsd` (no risk cap by default; a given cap is honoured). Every skipped or
  reduced add or exit (position cap, stop too close, `maxRiskUsd`, a scale-out that would leave nothing) is written to `actions[]` as
  kind `skipped`, text `PARTIAL: ...`, with the price, stop, requested size and risk (it used to reach the bridge log only).
- Probes P15, P16, P17 (chart toolbar: a button can be added through the ToolBar's bound item list) and `scripts/run-drawing-probes.ps1`;
  `scripts/apply-desk-fix-2026-10-18.ps1`. `design/ADVANCED-RR.md`: the Advanced Risk Reward drawing is placed by hand, the agent edits prices.

### Agent execution (D-062 to D-069)

DRAFT — candidate documentation refresh, 2026-10-03. Checked against source; real order behavior needs Playback verification.

- The opt-in `trader` profile has 51 tools, including nine execution tools on the trader's explicit instruction.
  `standard` remains 40 tools; the separate `observer` profile has 28 and no execution tools.
- C# trade routes, request ledger (`actions.json`), outcome states, reconciliation and silent notices are implemented.
  Accepted/pending is sent, not filled. Pre-send entry refusals can be corrected under the same request id.
- Every account uses the same order checks; `allowLive` is parsed and ignored, and status returns constant `true`.
- Settings persists the ceiling and each account's daily-loss toggle. Guard on watches realized plus unrealized loss
  and closes at the limit on every account; off lifts the block and requires no limit.
- `enter_position` requires explicit stop and size. A dollar stop works with quantity or risk sizing; Ultra's
  `trade.defaultStopUsd` remains Ultra-only. Arming an explicit plan above the ceiling refuses rather than cutting it.
- Held plans continue through `arm_plan` on instruction. New reasons: `REJECTED_BY_AGENT`, `DISARMED_BY_FLATTEN`.
  Triggered plans refuse interfering direct operations with `MANAGER_BUSY`. Rejected closes attempt stop restoration.
- Source: `TradeHandler.cs`, `EnterNow.cs`, `TradeGate.cs`, `DailyLossGuard.cs`, `TradeSettings.cs`, `profiles.ts` and
  `execution.ts`. Playback §4c, notice acronym exemptions and optional scoped observer keys remain open.

### Added
- **Ultra mode** (D-060/D-061): a switch in the new **Settings** tab. While on, a clear request the agent marks for
  Ultra (`draft_plan` `ultra: true`) is armed by the bridge at once, with the same checks as the trader's click and no
  pop-up. Only the trader turns it on; it keeps its state across restarts; `ultra_off` turns it off.
- **Enter now:** trigger `{ "now": true }` (judged as soon as the plan is armed) and stop `{ "type": "distance",
  "ticks": n }` (from the last price at the trigger). Ultra-only default stop $150 for the position when none is given.
- **Settings tab:** default stop, size and account (Chart Trader's account by default), protected drawing types, and
  **Delete all agent drawings** (works with no AI).
- `bridge_status` shows `trade` (Ultra, defaults, Chart Trader's account). `maxQtyCeiling: null` means no contract
  ceiling (D-061).
- **Kaze speaks plainly and finishes every move** (T-138): plain-English lines for every tool ("Drawing a zone on your
  chart.", then "Zone drawn."); no tool names or codes, guarded in CI. Each move plays to its end and holds about 1.5 s,
  with a short fade, and only a data problem, a fill or a refusal cuts in. The header reads "KAZE · VIA CLAUDE CODE"; the
  new-plan bubble says what the plan is (side, instrument, chart), never its name or the account.
- **Host-chart safety** (T-139, arm check A13): the bridge records the chart a plan is written for (instrument and period)
  when the draft is saved. Arm, Approve, Continue and `check_plan` refuse with `HOST_CHART_CHANGED` if that chart is now
  different (chart numbers can move after an update), and `HOST_CHART_UNKNOWN` for a plan drafted before this check:
  redraft. It only adds refusals. Plans carry `hostChart` on the wire.
- **Plan timing** (T-140): every plan records when it was drafted, armed, its trigger bar closed, the engine fired, the
  entry filled and the stop was accepted (`timing` on the wire; a Timing row on the card; the times in Activity). Stamps
  only: no order call changed.
- `scripts/typecheck-addon.ps1`: type-checks the AddOn, the helper and the core against the NinjaTrader DLLs on this PC
  (signatures only).
- **Downgrade note:** once plans carry `hostChart` or `timing`, a bridge built before 0.4.0's T-139/T-140 renames
  plans.json as corrupt and starts with no plans.
- **One approval per trade** (D-056): an entry plan can carry its own management (`manage: { rules }` with move_stop,
  breakeven, trail_stop, scale_out, exit_all and the new **scale_in**; `after: { bars_since_entry: n }` counts bars since
  the fill). One Arm click arms the trade; at the fill the bridge starts its management plan by itself. A scale-in grows
  the one stop by what filled (the added contracts are closed if it cannot grow). `maxQty` caps the whole position,
  `sizing.maxQty` the entry order, `maxRiskUsd` each add.
- A **new-plan pop-up** and **Kaze's new-plan bubble** (D-056): when the agent drafts or changes a plan, a small window
  shows it with Approve (one confirm row, arms exactly the revision shown), Reject and Later; Kaze's bubble opens it. It
  never takes the focus and its buttons ignore the keyboard. Each is switched in the Controls tab (`notify.json`).
- A **Reject** button on every draft card (D-056): the draft ends `cancelled REJECTED_IN_WINDOW`, goes to the Archive,
  and the agent sees the reason. The arm confirm row's Cancel is now "Not now" (it only closes the row).
- Conditions can compare two lines (D-055): `{ line: A, below: B }` / `{ line: A, above: B }`, e.g. "the band has turned
  bearish" (its upper plot under the lower one). Compared unrounded on the closed bar; an unreadable side cancels the plan
  (`LEVEL_MISSING`). Plans only for now; alerts later.
- Stops can hold the last pullback (D-052): `bar: { extreme_of_run: <condition>, within: n }` takes the low (long) or
  high (short) from the start of the newest run of bars where the condition held (e.g. closes below a line) up to the
  trigger bar. It fails closed (`STOP_UNRESOLVED`), and `check_plan` names the run it used. Works in management trails too.
- **Plan orders** (D-050 amended by D-063, T-079): with Controls → Plan orders on SIM, a plan that triggers sends a market entry and its
  stop (fill rules F1–F5: the stop follows the filled qty, a stop that cannot be placed or is not accepted in 3 s closes
  what filled); a scale-out resizes the stop first, then exits. `OrderGateway` is the only file that sends orders and it
  uses the same checks on every account (D-063). Fault injection for the Sim drills (`faultInjection` in
  `bridge.config.json`, T-080). `install-addon.ps1 -Live` refuses while a plan is triggered (exit 3).
- **Plans follow indicator lines** (D-051, T-134): any plan level (trigger, stop price, `after`, `move_stop.to`,
  `scale_out.at`) can be `{ indicator, plot, params?, offsetTicks? }`, a plot on the host chart read on the closed bar
  (e.g. "a 30-second candle closes above both lines of the trend band"). A line that cannot be read cancels the plan
  (`LEVEL_MISSING`). Reject and sequence stay condition alerts only.
- **Trade management** (PLANS.md §9, T-085–T-088): `draft_plan` with `intent: "manage"` follows an open position: move the
  stop, breakeven, trail it every N bars, scale out (qty or fraction, stop resized first), exit all at a time, each rule
  gated by an `after` condition with R levels; never loosens a stop; overrides an ATM's stop (D-048). Dry run by default
  (Controls → Trade management), Sim when switched. New plan state `completed`; `get_plan` lists `actions[]`.
- **Daily loss limit watched** (T-120): the Settings → Risk limits are enforced: at the limit the account is blocked until
  18:00 New York, its plans disarmed, one alert; orders are cancelled and positions closed
  identically on every account when its guard is on (D-068). Arm (A8) and trigger (T16) refuse a risk above the room left.
  `dailyLoss` in `bridge_status`.
- **Kaze** (D-037, D-049, T-100, T-101): the agent avatar in the bridge window header, animated per moment (reading,
  working, done, plan drafted, armed, fill on Sim, refused, worried), and **floating on the screen** outside the window
  (drag, size, speech bubble). The MCP server sends its client name (`X-NT8Bridge-Client`) for "via claude-code".
- **Playback**: the plan clock follows NinjaTrader's replay time while a Playback connection is up (inferred), so plans
  can be tried on Playback.
- **Plans in NinjaTrader, dry run** (T-076, T-077): plan routes and live checks; a **Plans tab** with one card per plan
  (trigger and stop in words, a confirm row before Arm, Disarm, Continue after a data drop); the engine judges armed
  plans on bar closes and logs "WOULD ENTER …" without sending anything. A restart disarms armed plans with one alert.
  **Archive** for ended plans (D-044).
- **Alerts that follow a line** (D-046, T-124–T-128): `create_price_alert` takes `levelFrom` instead of `level`: an
  indicator plot (VWAP, EMA, pivots, prior-day levels, any indicator on the chart, by name and plot), a drawing's edge or
  a fib level as labelled. Every trade is compared with the line (read every 250 ms); `on: "barClose"` compares a candle's
  close with the line on that candle. A line that jumps (a new session, a moved drawing) is not "reached".
- **Pattern alerts** (D-047, T-129–T-133): new tool `create_condition_alert` and route `POST /v1/alerts/conditions`: an
  alert whose `when` is a plan condition judged on each closed candle, with new pieces `reject` (touched and closed back:
  a failed break), `sequence` (step 2 within N candles of step 1), `indicator` levels and `stepBar`. Fires once. The new
  pieces are refused in plans until the owner opens them after G4.
- **Alert pop-up** (D-045): `popup: true` opens a window in NinjaTrader that stays until OK.
- **Alerts tab** in the bridge window: active alerts with a watching dot and a remove button (`REMOVED_IN_WINDOW`).
- **Eye button** (D-042, T-123): hides account names and dollar amounts on screen, for screenshots; the agent still
  receives every value. Bridge logs older than 30 days are deleted at start-up.
- `install-addon.ps1 -Live -Wait`: waits for NinjaTrader to recompile and reports it (0 running, 1 start failed, 2 no
  recompile); warns when a plan is armed.
- **Platform settings, queued** (T-054–T-059): tools `list_platform_settings`, `propose_setting_change`,
  `list_setting_proposals`; a **Settings queue** tab where only the trader approves or rejects; `nt8bridge-apply` writes
  approved changes to NinjaTrader's files offline with NinjaTrader closed, after a backup. Nothing is served until the
  trader picks an allow-list (T-055); connection and account settings can never be on it.

### Changed
- `bridge_status` switches gain `orders` and `manage` (`dry` | `sim`), window-only.
- **One-step agent disarm** (T-121, D-040): `disarm_plan` replaces `request_plan_disarm` and `confirm_plan_disarm`.
  The agent disarms one armed or held plan in one call when the trader asks; route `POST /v1/plans/{planId}/disarm`
  replaces `disarm-request` and `disarm-confirm`. Arming requires the trader's click or explicit instruction through `arm_plan` (D-062).
- Every alert on the wire has `kind` (`price` | `condition`), `levelFrom`, `levelAt` and `notWatchingReason`
  (additive; API 1.0). `list_alerts` accepts both alert shapes.
- The `AGENT_PAUSED` message no longer says the trader switched it off (the agent may have).

### Fixed
- `check_plan` returned an output-validation error instead of the reason when a condition could not be judged (a
  missing drawing, indicator plot or adapter value: `condition.value` is null with `LEVEL_MISSING` / `ADAPTER_ERROR`).
- Windows packaging: text-mode checksums, a zip fallback, and the installer accepts both checksum markers.

### Built early, not active yet
- Core of the daily loss limit (`DailyLossGuard`, T-120) and of trade management (`ManageEngine`, T-085, D-048): tested,
  not connected to plans or orders. Order features come after G4/G5, Sim first.

## [0.3.0] - 2026-09-28

### Added
- **Price alerts in NinjaTrader** (T-090, T-093): `tick` alerts from a market-data feed that needs no chart, and
  bar-close alerts from the chart helpers. A fired alert writes NinjaTrader's Alerts log and plays a sound, adds an
  `alert.triggered` event and an ALERT line in the bridge window. Alerts survive a restart. Nothing in alerts touches an
  order or a plan.
- **Agent and Plans switches** (T-119, D-039) in a new **Controls** tab: `pause_agent` and `disarm_all_plans` switch
  them off in one step; only the trader switches them on, in the window. While the Agent is off every route but status
  answers `423 AGENT_PAUSED` and the MCP server lists only `bridge_status`.
- **Settings → Risk** (D-041, D-043): a daily loss limit per account, stored only. **Not enforced yet** (T-120).
- **Control routes in NinjaTrader** (T-053): change an indicator parameter (the chart reloads its scripts), show or hide
  an indicator (no reload), change a chart's period (its tab must be selected), list chart-template names. Applying a
  template answers 501: NinjaTrader has no public API for it (PROBES §P9). A chart with a strategy refuses parameter and
  period changes (501, `probe: "P12"`) until T-061 decides how to handle it.

### Changed
- **Controls tab** (D-043): on/off pill switches; the Plans switch is locked while the Agent is off; Risk lists only
  the accounts you add.
- The alert tools say "not available on this NinjaTrader build" while the bridge serves no alerts.

### Fixed
- After a parameter or period change the chart restarts its helper, and for a moment the old one was still registered:
  the next call could fail with `HELPER_MISSING` or a 500. Those two routes now answer once the new helper is ready,
  and a read that meets the old helper answers `409 CHART_LOADING` (retryable).
- The installer kept every backup of the NinjaTrader files (`backups\install-*`); it now keeps the 5 newest, like the
  3 newest MCP server backups. Found in T-115 (32 backups on the owner's PC).

## [0.2.0] - 2026-09-28

First packaged release: one zip with an installer. Installed and checked on the owner's PC before tagging (BUILD-PLAN
T-115).

### Added
- **Price alerts** (D-035): alert book in the core, 3 MCP tools (`create_price_alert`, `list_alerts`, `remove_alert`)
  on the fake bridge. The NinjaTrader side is T-093.
- **Plan-engine core** (D-036): plan model, strict parser, static checks, hash, store and state machine, expression
  evaluator, adapter contract with the `sample` adapter, trigger checks and fill rules as data. Nothing in it places an
  order.
- **Plan tools** (T-075, D-038): 8 MCP tools on the fake bridge (`list_plan_adapters`, `draft_plan`, `check_plan`,
  `list_plans`, `get_plan`, `discard_draft`, `request_plan_disarm`, `confirm_plan_disarm`). The agent drafts; only the
  trader can arm, in NinjaTrader. A bad plan is refused before it is sent, with the same issue codes as the core.
- **MCP tool annotations**: read-only, destructive and idempotent hints on every tool (TOOLS.md §0).
- **CI** on every push: core build and tests, MCP unit and contract tests (fake bridge), installer tests on Windows
  PowerShell 5.1 and PowerShell 7, and the release package.
- **Release package and installer**: `nt8-agent-bridge-<version>.zip` with `install.ps1`, which handles install,
  upgrade (with backups), reinstall and uninstall. It keeps your data, and it registers with Claude Code only when asked.
- Adapter author guide (`docs/ADAPTERS.md`), trader's guide (`docs/GUIDE.md`) and a privacy note (`docs/PRIVACY.md`,
  draft for the owner's review).
- **Structured results**: the read tools declare an MCP output schema and also return their data as
  `structuredContent`.
- **Secret scan and dependency checks** in CI: gitleaks over the whole history, `npm audit` for shipped packages, the
  NuGet vulnerable-package check. Dependabot for npm, NuGet and GitHub Actions.

### Changed
- README: status per phase, what works today, how to run the tests.

## [0.1.0] - 2026-09-27

First build, run on the owner's PC (NinjaTrader 8.1.8.2, Sim). Not packaged.

### Added
- **Read**: 12 MCP tools for charts, bars, indicator values, screenshots, instruments, accounts, positions, orders, open
  risk and events (gate G1 accepted).
- **Draw**: zones, lines and 14 NinjaTrader drawing tools, plus update and delete (gate G2 accepted).
- **Control** on the fake bridge: indicator parameters and visibility, chart period, chart templates. The NinjaTrader
  side is T-053.
- The Agent Bridge window, the loopback bridge with a per-start access key, and credential redaction (D-007).
