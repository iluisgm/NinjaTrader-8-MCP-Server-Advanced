# Probes: verified facts from the PC

Results of the `Runs on: PC` probe tasks in `BUILD-PLAN.md`. Each section says what was **observed** on the owner's
machine, with the NinjaTrader version. No account names, values or screenshots.

---

## P1 Compiler (T-004)

**Date:** 2026-09-26 · **NinjaTrader:** 8.1.8.2 (Help > About; same as `NinjaTrader.exe` FileVersion)

**Method:** with NinjaTrader closed, `addon/Probes/AgentBridgeCompilerProbe.cs` was copied into
`bin\Custom\AddOns\`. NinjaTrader started, NinjaScript Editor, F5 → **clean, no errors**. The rebuilt
`bin\Custom\NinjaTrader.Custom.dll` (timestamp of that compile) contains the probe's type and method names, so the file
was really part of the compile, not skipped. NinjaTrader closed → probe deleted → started → F5 → clean.

| # | Feature | Result |
|---|---|---|
| 1 | `StringInterpolation` | ✔ |
| 2 | `NameOf` | ✔ |
| 3 | `ExpressionBodied` | ✔ |
| 4 | `NullConditional` | ✔ |
| 5 | `OutVar` | ✔ |
| 6 | `PatternMatchingIs` | ✔ |
| 7 | `PatternMatchingSwitch` | ✔ |
| 8 | `LocalFunction` | ✔ |
| 9 | `ValueTuple` (`(int a, string b)`) | ✔ |
| 10 | `DefaultLiteral` | ✔ |
| 11 | `ThrowExpression` | ✔ |
| 12 | `RefLocal` | ✔ |
| 13 | `ReadOnlyStruct` | ✔ |
| 14 | `DigitSeparator` (`1_000`) | ✔ |
| 15 | `InParameter` | ✔ |
| 16 | `ConcurrentDictionary` | ✔ |
| 17 | `TaskRun` (`Task.Run`) | ✔ |
| 18 | `TcpListenerType` | ✔ |
| 19 | `Sha256` | ✔ |
| 20 | `XDocumentType` (`System.Xml.Linq`) | ✔ |

**Verified:** NinjaTrader 8.1.8.2 compiles every C# 7.3 feature on the list, and `System.Net.Sockets`,
`System.Security.Cryptography`, `System.Collections.Concurrent`, `System.Threading.Tasks` and `System.Xml.Linq` resolve
without adding references.
**Not verified:** the exact language version NinjaTrader passes to its compiler. Features newer than 7.3 were not
tested, so the plan must not rely on them.

**Recommendation:** keep C# 7.3 / .NET Framework 4.8 as in the Ground rules. No change to `core/`.

---

## P2 AddOn lifecycle (T-030)

**Date:** 2026-09-26 · **NinjaTrader:** 8.1.8.2. Source: the bridge log (`addon state … instance … thread …` lines).

**Verified (observed):**
- `AgentBridgeAddOn : AddOnBase` loads after F5 and goes `SetDefaults → Configure → Active`, all on the same thread,
  within 1 ms. `Active` is the right state to start the host. No throwaway `SetDefaults → Terminated` instance was seen
  in these runs (the owner guard stays anyway).
- **F5 with NinjaTrader running:** the old instance reaches `Terminated` and its host stops **before** the new assembly's
  instance reaches `Active` (~150 ms later); the new host bound port 47651 on the first attempt. Instance ids restart at
  1, confirming each assembly has its own statics.
- **NinjaTrader exit:** `Terminated` (on a different thread than start), host stopped, `session.json` deleted.
- A new access key on every start (first 6 chars compared, not recorded).
- `NinjaTrader.Core.Globals.ProductVersion` (string) → `8.1.8.2` ✔. `Globals.GeneralOptions.TimeZoneInfo` ✔ (value not
  recorded). `Connection.Connections` (static `Collection<Connection>`) with `Options.Name` + `Status` ✔; the lock on
  the collection is still *inferred* to be the right convention.
- Only `127.0.0.1:47651` listens. No token → 401; `Origin` → 403.

**Notes:**
- Requests refused by the server's guards (401/403) happen before the handler, so they are not in the request log.
- Signatures above were also checked beforehand by reflection-only loading of `NinjaTrader.Core.dll` (signatures, not
  behaviour).

---

## P3 Chart identity (T-031)

**Date:** 2026-09-26 · **NinjaTrader:** 8.1.8.2 · Sim connection, market closed (Saturday). Source: `/v1/charts` and
the bridge log (`helper state …` lines). chartId = one per `ChartControl` (`ConditionalWeakTable`).

| Action | chartId | Observed |
|---|---|---|
| Change the chart's period by hand (30 Second → 1 Minute) | **same** (`c1`) | The `ChartControl` survives. The helper is re-created: old instance `Terminated` → new one `SetDefaults → Configure → DataLoaded → Historical → Transition → Realtime` and re-registers on the same id. |
| Add an unrelated indicator (Indicators dialog → OK) | **same** | Same re-creation of the helper as above, ~10 ms. |
| Workspace close + reopen | **new** (`c11`…`c20`) | New `ChartControl`s; old ids not reused. Helpers re-register and reach `ready`. |
| Close the chart tab, open a new one with the helper | **new** (`c21`) | The closed chart's id disappears from `/v1/charts`. |

**Helper state transitions (verified):** `SetDefaults → Configure → DataLoaded → Historical → Transition → Realtime`.
`ChartControl` is already set at `Configure` and at `DataLoaded` (registration happens at `DataLoaded`). `Realtime` is
reached even with the market closed. NinjaTrader also creates throwaway instances (`SetDefaults → Terminated`, and
Indicators-dialog copies that reach `Configure` with `ChartControl` set but never `DataLoaded`); they never register.
On a re-creation the old instance can terminate before or after the new one registers; the registry only removes the
helper that is still registered.

**Charts without a helper:** found through `NinjaTrader.Core.Globals.AllWindows` → `Chart` → `MainTabControl.Items` →
`ChartTab.ChartControl`, each window read on its own dispatcher. Works: every tab of every chart window is listed with
`helper: "missing"` (10 tabs in 2 windows in this run).

**Consequences for the design:**
- chartId is stable across period changes, so **D-016 (period change cancels a plan) cannot rely on a chartId change**:
  the plan engine must compare the chart's period itself.
- Drawings keyed by chartId would survive a period change; keyed by instrument + period (T-040) they will not.

**Not verified:** ids after an F5 recompile (each assembly has its own registry, so ids are expected to restart at `c1`
while NinjaTrader keeps running).

---

## P4 Bars and `BarsRequest` (T-032)

**Date:** 2026-09-26 · **NinjaTrader:** 8.1.8.2 · Sim connection, market closed (Saturday).

**Verified (observed):**
- **Chart bars inside the helper:** `ChartControl.Dispatcher.InvokeAsync` + `TriggerCustomEvent(Action<object>, object)`
  runs the read **synchronously** (the helper checks this and would throw otherwise). `Bars.GetTime/GetOpen/GetHigh/
  GetLow/GetClose/GetVolume(long)` read fine there.
- **Bar time = the time shown in the Data Box (`T`)**, in the display time zone: two bars on a 2-minute chart matched the
  Data Box exactly (time, O, H, L, C, V), checked by the owner. The time is the bar's close time stamp (`T 16:58:00` for
  the bar covering 16:56–16:58), as API.md assumed.
- **`BarsRequest` works from the AddOn** on a bridge worker thread: `new BarsRequest(instrument, barsBack)` with a
  `BarsPeriod`, `Request(callback)` answered in < 1 s; its newest bar matched the chart's. → `features.barsRequest`
  can be `true` (set in T-037). `Instrument.GetInstrument(name, create)` creates the instrument by default; the bridge
  passes `create: false`.
- Errors: unknown chart → 404 `CHART_NOT_FOUND`; chart without helper → 409 `HELPER_MISSING`; `count=2001` → 422;
  `count=0` / `before` without offset / Renko period → 400; unknown instrument → 404 `INSTRUMENT_NOT_FOUND`.

**Findings that matter later:**
- **After an F5 recompile, helpers already on charts keep running the old assembly** and stay registered in the old
  assembly's registry, so the new bridge reports every chart as `missing`. A **Reload NinjaScript** (F5 on the chart)
  re-creates them from the new assembly and they register again. (A NinjaTrader restart does the same.)
- **"Forming" with the market closed:** with `Calculate.OnBarClose`, NinjaTrader does not close a bar until the next
  tick arrives. On a weekend the session's final bar (17:00) is therefore still the "forming" bar, and the default
  `/bars` call (without `includeForming`) ends one bar earlier than the chart shows. `includeForming=true` returns it
  with `lastIsForming: true`.
- `/v1/bars` reports `lastIsForming: false` always; whether its newest bar can be incomplete during the session is
  **not verified** (market closed).

---

## P5 Chart state and indicator values (T-033)

**Date:** 2026-09-26 · **NinjaTrader:** 8.1.8.2 · Sim, 1-minute chart with EMA(21), VOL and the helper.

**Verified (observed):**
- `ChartControl.Indicators` (an `ObservableCollection` of `IndicatorRenderBase`) lists the chart's indicators in the
  order of the Indicators dialog, including our helper (excluded by type).
- Parameters = public properties with `[NinjaScriptProperty]`: EMA → `Period` (int, value 21, `[Range]` min 1, no max
  → `null`), editable. VOL has none. Read by reflection on the chart's dispatcher.
- Plot names from `Plots[k].Name` (`EMA`, `Volume`); values from `Values[k].GetValueAt(i)` guarded by
  `IsValidDataPointAt(i)`. EMA at the last closed bar matched the Data Box (owner confirmed; the Data Box shows 2 decimals, the bridge full precision).
- **`Name` is the Label from the Properties grid**, user-editable; VOL leaves it blank (`" "`). The bridge therefore
  reports `name` = the indicator's type (`EMA`, `VOL`), which is stable, and `displayName` = NinjaTrader's
  `DisplayName`.
- **`Panel` is the setting, not the panel:** `-1` for "same as input series". The bridge reports
  `ChartPanel.PanelIndex + 1` (price panel = 1, VOL's new panel = 2), matching NinjaTrader's own numbering.
- Errors: `ids=i9` → 404 `INDICATOR_NOT_FOUND`; `count=501` → 422.

**Added for D-007:** a parameter whose name looks like a credential (license, serial, e-mail, user, login, password,
token, key…) is returned as `"[REDACTED]"`, read-only. Vendor indicators can carry license keys as properties, and the
key-based scrubber cannot see them (the parameter name is a JSON value, not a key).

**Found:** the Redactor scrubs `drawings.user` in the chart state (API.md field name matches the redaction pattern
`user(name)?`). See `## Plan issues`.

**Inferred, not verified:** an indicator computed on another data series gets `null` values (series length differs from
the chart's bars); no such indicator was tested.

---

## P6 Accounts, positions, orders, risk (T-034)

**Date:** 2026-09-27 · **NinjaTrader:** 8.1.8.2 · Market closed, so the test used the **Playback** connection
(Market Replay) and the **Playback101** account instead of Sim101 with live data; a second run with live data on a Sim
account is planned.

**Verified (observed):**
- **sim vs live:** `Account.Provider` is `Provider.Simulator` for Sim101 and `Provider.Playback` for Playback101; the
  bridge reports both as `sim`. Accounts on broker connections report `live`. Anything else is `live` (unknown =
  live, API.md §5.3). 10 accounts listed; names never recorded here. Owner confirmed (2026-09-27) that every
  account reported `sim` is a NinjaTrader sim account and every `live` one is on a broker connection.
- **Positions / orders match the Control Center** (owner): a long position with a stop-limit order for the full
  quantity; the order's stop and limit price are read live from the `Order` (`StopPrice`, `LimitPrice`).
- **Risk:** `riskToStops` matched a hand calculation with the position fully protected, and with 3 contracts against
  a 2-contract stop (`protectedQty 2`, `unprotectedQty 1`, note `UNPROTECTED`).
- **`settling`:** a watcher polling every 200 ms saw `settling: true` on the first poll after a manual fill and for
  ~1 s, then `false` (window `ExecutionTracker.SettlingMs` = 1000).
- `Account.All`, `account.Positions`, `account.Orders` were copied under `lock` (the lock convention is still
  *inferred*); `Account.ExecutionUpdate` fires for manual fills; listeners are detached when the bridge stops.
- `Account.Denomination` is NinjaTrader's `Currency` enum (`UsDollar`); the bridge maps it to ISO 4217 (`USD`).
- `Position.GetUnrealizedProfitLoss(PerformanceUnit.Currency)` works without a price argument (optional, NinjaTrader
  picks the price).

**Notes:**
- `avgPrice` is NinjaTrader's exact average (e.g. 3 fills → a value off the tick grid); the Control Center shows it
  rounded. It is not tick-rounded, so `riskToStops` uses the exact value.
- `lastFillTime` is when the bridge received the execution (wall clock). In Playback the chart shows the replay clock,
  so the two differ; with live data they should agree (not verified).
- `origin`: ATM order names (`Stop1`, `Target1`…) → `atm`; everything else `unknown` for now (manual vs strategy is
  not told apart). A stop placed by hand in Chart Trader was `unknown`.
- Order `time` = `Order.Time`, formatted like bar times (display time zone, *inferred*); in Playback it is the replay
  time.

## P7 Instrument and screenshot (T-035)

**Date:** 2026-09-27 · **NinjaTrader:** 8.1.8.2 · Sunday, market closed; Sim connection.

**Verified (observed):**
- **Screenshot, first attempt ✘:** `RenderTargetBitmap` of the `ChartControl` (a WPF `Grid`), drawn through a
  `VisualBrush` at the screen DPI, returns an image that is **blank** except for WPF chrome (one arrow button).
  NinjaTrader draws the price and indicator panels with SharpDX, which `RenderTargetBitmap` does not capture.
- **Screenshot, NinjaTrader's own capture ✔:** `Chart.GetScreenshot(ShareScreenshotType.Chart)` on the chart's
  window (`Window.GetWindow(chartControl) as Chart`), called on the window's dispatcher, returns the full chart:
  candles, indicator plots, the volume panel and both axes (PNG checked by Claude; owner may re-check). Signature, from reflection:
  `RenderTargetBitmap GetScreenshot(ShareScreenshotType screenshotType, FrameworkElement customElement = null)`,
  virtual, declared on `NTWindow` and overridden by `Chart`. It captures the window's **selected** chart tab.
- Sizes: about 1060×1330 px at native size; 60–150 KB PNG; 60–210 ms per call. `maxWidth=400` → 400×503
  (`TransformedBitmap` scale). Nowhere near 4 MB, so the shrink loop never ran.
- **Hidden tab:** a chart whose tab is not selected has `ActualWidth` 0 / `IsVisible` false; the route answers
  `501 UNSUPPORTED` with `details.probe = "P7"` in 1–4 ms, and never captures the wrong tab. 5 of 11 charts were in
  unselected tabs. Minimized windows: not tried.
- The helper is not needed: charts without it (`missing`) are captured too.
- DPI: the capture is at the screen's pixel size; no scaling issue seen (screen scale not recorded).
- **Instrument:** `Instrument.GetInstrument("MNQ 12-26", false)` → `MasterInstrument.Name` `MNQ`, `TickSize` 0.25,
  `PointValue` 2, `Currency` `UsDollar` → `USD`, `TradingHours.Name` "CME US Index Futures ETH".
  `GetInstrument("NOPE 99-99", false)` returns null (no exception) → 404.

**Not verified:**
- `lastPrice` / `lastPriceTime` were `null` (no last trade in `Instrument.MarketData.Last`, market closed). With live
  data they should be filled; the time zone of `MarketDataEventArgs.Time` is *inferred* to be the display time zone.
- Minimized chart window.

**Note:** screenshots can show fills, Chart Trader and account names. They are never saved in this repo.

**Live install (D-031), observed 2026-09-27:** with NinjaTrader running, `install-addon.ps1 -Live` rewrote one changed
AddOn file; NinjaTrader compiled by itself and a new bridge was listening after ~8–10 s (new `startedAt` and session
token), twice in a row, with no compile error on screen and the routes answering. As after an F5 compile, every
helper was `missing` until reloaded (§P4). Not tried live: a change to `AgentBridgeHelper.cs` (excluded by design), a
deleted file, a compile error.

**Automatic chart reload (D-032), observed 2026-09-27:** `ChartControl.OnReloadNinjaScriptHotKey(cc, <F5 KeyEventArgs>)`
called from code ran without error but reloaded nothing. `ChartCommands.ReloadNinjaScript` (a public static
`RoutedCommand`), executed with the `ChartControl` as target, reloads the chart: after a `-Live` recompile the two
helper charts in selected tabs were `ready` again within ~8 s, twice. A chart in an unselected tab accepted the command
but its helper did not register until the tab is shown (*inferred*: NinjaTrader starts a hidden tab's indicators
lazily). Not tried: a chart with a strategy (skipped by design).

## P8 Drawings (T-042)

**Date:** 2026-09-27 · **NinjaTrader:** 8.1.8.2 · live data after the 18:00 ET open, then disconnected; Sim account.

**Verified (observed):**
- **Drawing from the AddOn:** `Draw.Rectangle / HorizontalLine / Ray` (NinjaScript sources in `bin\Custom\DrawingTools`,
  read only) called with the helper as owner, inside the helper's `RunOnChart` (TriggerCustomEvent): a zone appeared on the
  1-minute chart at the right prices, from the first loaded bar to the right edge ("to: null" = last bar + 365 days).
  The **fill opacity is honoured** (25 %: a translucent grey band). The label is kept in the store but **not drawn** (v1).
- **User vs indicator:** `DrawingTool.IsUserDrawn` tells them apart (public). A hand-drawn Horizontal Line → `user`;
  the owner's indicators' Region / Rectangle / Text objects (hundreds per chart) → `indicator`. `DrawnBy` also exists.
  Manual drawings **are** in the helper's `DrawObjects`. A **global** hand drawing (tag starts with `@`) is listed on
  every chart of the instrument.
- **Changing a hand drawing (D-024):** setting `Stroke` (new frozen brush, width, dash) and `ChartAnchor.Price`, then
  `ForceRefresh()`: restyle (width 3, green) and move (+4 ticks) both returned the new values; the bridge log has the
  before/after of each change. Owner's visual confirmation not given.
- **Deleting a hand drawing:** `RemoveDrawObject(tag)` from the helper removes a hand drawing too; for a global drawing
  the other charts follow within a moment. Refused without a code (409), done with a dry-run code. The bridge log keeps
  its type, tag, anchors and style.
- **Period change:** the helper reloads; on 2 Minute the chart-scope 1-minute zone was removed, back on 1 Minute it was
  painted again ("painting 1 agent drawing(s)"); the chartId stayed the same.
- **NinjaTrader restart:** `drawings.json` kept the zone; once the new helper reached Realtime it was painted again.
- **Lag (fixed):** a zone with no end was a rectangle ending 365 days after the last bar; on a 30-second chart that made
  scrolling lag badly (owner). Full-width zones are now NinjaTrader's `RegionHighlightY` (no time anchors): smooth
  (owner). A zone with a start and no end is a rectangle to 20 bar-lengths past the last bar, repainted at each bar close.
- **Scope `chart`** is "this instrument and period": a zone drawn on one 1-minute MNQ chart also shows on a second
  1-minute MNQ chart (API.md §5.5, by design).
- **Compile at start:** after an install with NinjaTrader closed, NinjaTrader did **not** compile at start (it ran the
  previous build). Rewriting one AddOn file while it runs (`install-addon.ps1 -Live -Touch`) recompiled everything,
  including the new helper, in ~10 s; the automatic reload (D-032) then put the new helpers on the charts.

**Not verified:** a restyled hand drawing surviving a workspace save; the zone surviving on a chart that runs a strategy
(D-032 does not reload those: F5 by hand).

## P9 Live chart control (T-050)

**Date:** 2026-09-27 · **NinjaTrader:** 8.1.8.2 · live data · a temporary probe AddOn (`addon/Probes/ControlProbe.cs`,
not a route) triggered by a file in the bridge folder; everything on the chart window's UI dispatcher; charts with a
strategy refused. The probe was deleted afterwards (bin\Custom and the repo) and NinjaTrader recompiled without it.

| Operation | Result | Mechanism (exact API) | Side effects |
|---|---|---|---|
| Indicator parameter | ✔ | Set the public `[NinjaScriptProperty]` on the live indicator (reflection), then `ChartCommands.ReloadNinjaScript.Execute(null, chartControl)` | Setting the property alone changes nothing on screen. The reload reloads **every** script on that chart (a strategy would restart: refuse those charts). EMA 8 → 9 → 8 on the 1-minute chart: after the reload the bridge read Period 9 and new values. The helper reconnects by itself. |
| Indicator visibility | ✔ | `IndicatorRenderBase.IsVisible = false/true` (public setter), then `chartControl.InvalidateVisual()` | Immediate, **no reload**. VWAP hidden and shown again on the 1-minute chart (screenshots before/after). |
| Chart period | ✔ | The chart window's toolbar box `NinjaTrader.Gui.Tools.IntervalSelector` (`#intervalSelector`): set `.Interval = new BarsPeriod{…}` | Same as a click: the chart reloads its bars, the box, the tab name and the window title all show the new period; chartId kept; helper stays ready. 1 → 2 → 1 Minute. |
| Chart period (rejected way) | ✘ | `ChartBars.Properties.BarsPeriod = …` + `ChartControl.GetBars(chartBars, false)` | The data changed but the toolbar box kept the old period: inconsistent, not used. |
| Chart template | ✘ | Public: only `Chart.OnLoadTemplate()` (opens the file dialog, takes no name). `ChartControl.TemplateLoad(string fileName)` exists but is **non-public**: not used (unsupported, may break with any NinjaTrader update; a template also replaces every indicator on the chart). | Listing the names works (file names in `Documents\NinjaTrader 8\templates\Chart`, names only). |

**`features` for T-053:** `indicatorParameter: true`, `indicatorVisibility: true`, `chartPeriod: true`,
`chartTemplate: false` (501, `details.probe = "P9"`).
**Not checked:** whether a change marks the workspace dirty; undo (none of these has one).
**Correction (T-053, 2026-09-28):** a period change and a parameter reload both **restart** the chart's helper (the
old instance stays registered for about 200 ms). "Helper stays ready" above was seen too coarsely. The routes now
wait for the new helper (API.md §5.6).

## P11 Price feed and raising alerts (T-090)

**Date:** 2026-09-28 · **NinjaTrader:** 8.1.8.2 · live data (MNQ 12-26, overnight session) · a temporary probe AddOn
(`addon/Probes/AlertsProbe.cs`, not a route, not committed) triggered by a file in the bridge folder. Every guessed API
was called through reflection. `Select-String` for `Submit|CreateOrder|ChangeOrder|Cancel\(|Flatten` on the probe: empty
before each install. The probe was then deleted from `bin\Custom` and the repo, and NinjaTrader recompiled without it
(features unchanged). **The owner was away:** steps 1 and 4 (they need the probe indicator on a chart) were not run,
and nobody watched the screen or listened for a sound.

| Step | Result | API (exact) | Thread, side effects |
|---|---|---|---|
| 1 Raise from an indicator | not run | — | Needs the owner (add `AgentBridgeHelperProbe` to a chart). |
| 2 Raise from the AddOn | ✔ (visible effect verified 2026-09-28 15:45, owner watching) | `static void NinjaTrader.NinjaScript.Alert.AlertCallback(Instrument instrument, object source, string id, DateTime time, Priority priority, string message, string soundLocation, Brush backBrush, Brush foreBrush, int rearmSeconds)`, one overload | Called 3 times (id `AB_PROBE_T090`, `Priority.High`, `Alert1.wav`, rearm 0): twice on a thread-pool thread 1.5 s apart, once on the UI dispatcher. No exception. `Alert.AlertHistory` (static, `ReadOnlyDictionary<string, …>`) then held **1** entry whose key is not our id; `ResetAlertHistory(string workspace)` suggests it is keyed by workspace (inferred). **Second run, owner present (15:45, a new minimal probe AddOn, same deletion rule):** A = id `AB_T090_A`, rearm 60, `Alert1.wav`; B = the same id 4 s later; C = id `AB_T090_C`, rearm 0, `Alert2.wav`, all on one thread-pool thread. Alerts Log showed **A and C** (instrument MNQ 12-26, Source **"NinjaScript"** whatever `source` is passed, Priority High, our message); **B was suppressed** (same id inside its rearm window); the owner heard **2 sounds**. |
| 3 Sound files | ✔ | `Globals.InstallDir` + `sounds` | 18 files, including `Alert1.wav`–`Alert4.wav` (names only). Which one step 1 uses by default: not run. |
| 4 Tick feed A (`OnMarketData` in the helper) | not run | — | Needs step 1's probe indicator. |
| 5 Tick feed B (AddOn subscription, no chart) | ✔ | `new NinjaTrader.Data.MarketData(Instrument)`, event `Update` (`EventHandler<MarketDataEventArgs>`); `e.MarketDataType` | 60 s: 2,283 events (Last 410, Bid 861, Ask 845, DailyVolume 161, one each of DailyHigh, DailyLow, LastClose, Opening, OpenInterest, Settlement). All on **one** non-UI thread (not the caller's). After `Update -=`: **0** events in 5 s. `MarketData` is **not** `IDisposable`. The recompile that removed the probe went cleanly (nothing measured beyond that). |
| 6 Built-in alerts from code | *signatures only* | `NinjaTrader.NinjaScript.Alert` has `Conditions`, `Actions`, `ConditionsOperator`, `RearmType`, `IsEnabled`, `RegisterHost(IAlertHost)`, `RearmAlert(id)`, event `AlertEvent`; also `AlertCondition`, `AlertConditionItem`; window types in `NinjaTrader.Gui.Alerts` (`AlertsWindow`, `AlertLogEntry`, `AlertListener`) | 71 public types with "Alert" in the name. Reflection proves signatures, never behaviour (RULE 2). Creating, listing or removing one of NinjaTrader's own alerts was **not tried**; no documented API is known: treat as ✘ unless the owner asks for it. |

**Tick feed (for T-093):** B works without a chart and delivers every Last trade on one background thread: the
candidate. A was not tested. `features.alertTick` stays `false` until T-093 builds it.
**Raise path (for T-093):** `Alert.AlertCallback` from the AddOn: verified, line in the Alerts Log and its sound. Use a
**unique id per raise** (an alert fires once, D-035), so `rearmSeconds` never suppresses one.
**Not run, not needed:** steps 1 and 4 (the indicator path and tick feed A): the AddOn path and feed B cover T-093.

## P12 Moving levels for alerts (T-124)

**Date:** 2026-09-28 · **NinjaTrader:** 8.1.8.2 · live data (MNQ 12-26, overnight) · owner's 5 Minute chart with the
helper · a temporary probe AddOn (not committed; order grep empty; deleted from `bin\Custom` after the run) triggered by
a file in the bridge folder; a test fib retracement drawn by the agent and deleted after. Evidence: pass/fail and
timings only (Rule 1).

| Step | Result |
|---|---|
| 1 Calculate mode of the chart's indicators (`ind.Calculate`) | ✔ read. VWAP, Pivots and the prior-day OHLC indicator run **OnBarClose**; EMA runs **OnEachTick**; others mixed. |
| 2 Do plot values move inside the bar? (read every 250 ms for 60 s) | ✔ EMA: the forming bar's value was valid in every read and took 24 distinct values in one bar. VWAP, PP, R1, Prior Close: the forming bar's value was never valid; the last closed bar's value did not change. **An alert can only follow what the indicator computes; it matches the chart.** |
| 3 Cost of reading 5 plots every 250 ms from the AddOn (`RunOnChart`) | ✔ 236 reads, 0 timeouts; median 0.4 ms, p95 10 ms, one outlier 441 ms. NinjaTrader CPU (all cores) 4.3 % idle vs 4.1 % while polling: no measurable cost. |
| 4 Fib level prices | ✔ `FibonacciRetracements.PriceLevels` is a `List<PriceLevel>` (`Value` = percent, `IsVisible`); `PriceLevel.GetPrice(double, double, bool)` exists. **The chart's labels put 100 % at the first anchor and 0 % at the second** (seen on a screenshot): the label price is `second + (first − second) × pct/100`. `GetPrice(first, second − first, false)` gave the reverse, so T-127 must use the label formula (or `GetPrice` with the anchors swapped, checked against the labels). |

**For T-127:** poll the watched plots from the AddOn on the chart's thread (every 250 ms, only plots that have an
alert, nothing when there are none): **no helper change, no closed install**. A plot that runs OnBarClose changes at bar
close only; the trader can set that indicator to "On price change" to make its line (and the alert) follow the price.

## P13 Session P&L and existing auto-liquidation (T-122), part 1: signatures and docs

**Date:** 2026-09-29 · **NinjaTrader:** 8.1.8.2 · read from `NinjaTrader.Core.dll` on disk by reflection in a separate
Windows PowerShell process (the running NinjaTrader was not touched; nothing was called). **Signatures only: reflection
proves names and types, never behaviour (RULE 2).** Part 2 (runtime values, update rate, reset) runs after the G4
expiry test with a temporary probe on Sim101 only.

| Question | Found (signatures) |
|---|---|
| Session P&L values | `Account.Get(AccountItem, Currency)` → double; `AccountItem` has `RealizedProfitLoss`, `UnrealizedProfitLoss`, `GrossRealizedProfitLoss`, `NetLiquidation`, `CashValue`, `Commission`, `Fee`, `WeeklyProfitLoss`, `TrailingMaxDrawdown` and also `DailyLossLimit`, `WeeklyLossLimit`, `DailyProfitTrigger`, `WeeklyProfitTrigger`. Push updates: event `Account.AccountItemUpdate` (`AccountItemEventArgs`: Account, AccountItem, Currency, Time, Value). |
| Built-in auto-liquidation | `Account.DailyLossLimit` (double, get/set, per account), `Account.IsAutoLiquidationEnabled` (bool, get/set, **static: one global switch, not per account** — found by the type-check), `Account.LiquidationState` (`Fail`, `ValidationFail`, `Disabled`, `Enabled`, `Excluded`), event `Account.AccountLiquidationChanged` (Name, Fcm, LiquidationState). |
| Size limits per instrument | Risk templates: `Account.Risk` (`NinjaTrader.Cbi.Risk`), `InstrumentRisk` with `MaxOrderSize`, `MaxPositionSize`, `IsEnabledForTrading`, margins. |
| Cancel while Submitted | `Account.Cancel(IEnumerable<Order>)`, `CancelAllOrders(Instrument)`, `CancelOrdersByOcoID`; `OrderState` has `Submitted`, `CancelSubmitted`, `CancelPending`, `AcceptedByRisk`, … **Behaviour not tested** (needs orders: after G4, Sim only, T-079/T-080). |
| Lock an account | No account-level "lock" member found; `InstrumentRisk.IsEnabledForTrading` and the liquidation state are the candidates (*inferred*). |

**Docs (NinjaTrader support forum, read only):** for accounts with NinjaTrader's Account Risk settings, when the Daily
Loss Limit is reached "all of your working orders will be canceled and your positions will be liquidated", and the
account cannot trade for the rest of the session; the loss is net P&L (realized + open, fees and commissions) from the
session start (5:00 PM CT); it is a trigger, not a guaranteed cap (slippage). *Which accounts this applies to (NinjaTrader
Brokerage vs. other brokers and prop firms) is not verified: the owner checks with the broker (T-084 Q1–Q3).*

**For T-120 (inferred, to confirm in part 2):** read P&L through `AccountItemUpdate` (+ `Get` at start); where the account's
own auto-liquidation exists and is enabled, it can be the first line and the bridge's limit the backup (D-041 asks
"first line or backup"). The bridge never sets these properties (they are the owner's account settings, Rule 4).

**Part 2a, 2026-09-29 09:13 New York** (temporary read-only probe on Sim101; the account was flat and no data feed was
connected; values kept local, not recorded). *Verified:* `Get(item, Currency.UsDollar)` returns for all 8 items tried
(realized, unrealized, gross realized, net liquidation, cash, commission, daily loss limit, weekly P&L), no exception;
`IsAutoLiquidationEnabled`, `DailyLossLimit` and `LiquidationState` read. `AccountItemUpdate` over 60 s: one event
each for 6 cash/margin items, none for P&L items, all on one thread. **Not measured:** how often realized/unrealized
P&L update with an open position and live data, and when the daily values reset (part 2b: a Sim position placed by
the owner, live data, the same probe). Probe copy deleted after the run.

## P10 Platform settings (T-054), part 1: what NinjaTrader exposes to code

**Date:** 2026-09-29 · read by reflection from `NinjaTrader.Core.dll` on disk (names and types only; no value read; the
running NinjaTrader not touched). **Signatures only (RULE 2).** Options live in static `NinjaTrader.Core.Globals`
properties: `GeneralOptions`, `TradingOptions`, `MarketDataOptions`, `StrategiesOptions`, `AtiOptions`, `RmsOptions`,
`ServerOptions`, `AdminOptions` and the broker link option lists. Their properties are public with setters (e.g.
`GeneralOptions.ShowToolTips`, `TradingOptions.AutoClosePosition`). *Inferred, not verified:* setting one from code
changes it live; whether and when NinjaTrader saves it to `Config.xml` is unknown (a Sim check before any settings route).
The candidates and Claude's safety proposal: `design/settings-candidates.md`.

**Part 2, 2026-09-29** (copies of `Config.xml` / `UI.xml` made with NinjaTrader closed, outside the repo, paths and
value types only, login and broker-link subtrees skipped, copies deleted). *Verified (read):* `Config.xml` holds each
options page as `<Page>/<Page>/<Option>` with the same names as the `Globals.*Options` properties; `UI.xml` holds hot
keys as `HotKeys/<Group>/<Group>/<Action>Serialize` (6 groups: chart, global, order entry, SuperDOM, Market Analyzer,
NinjaScript Editor; a key gesture as text). *Inferred (reflection, signatures only):* hot keys are exposed live through
static `NinjaTrader.Gui.HotKeys.HotKeysManager.<Group>HotKeys`. Claude's proposal: no hot key on the agent's list.


## P14 Chart window tabs after a recompile (2026-09-29, inferred from the bridge log)

After an AddOn recompile, NinjaTrader re-creates the indicators of the **selected** tab of each chart window only; the
helpers on the other tabs register when their tab is shown (log: each recompile registers the selected tab's helper,
never the others; the 5-minute tab's helper was ready while it was selected at 09:14 and "missing" after the 11:32
recompile with the 2-minute tab selected). Effect: alerts and plans on an unselected tab stop watching
(`HELPER_MISSING` / `NO_PRICE_SOURCE`) until the trader clicks that tab once. *Not verified* by a test that selects the
tab. First diagnosis (commit 642aec3, "a helper reports the selected tab") was wrong: each helper really sits on its own
tab; the defensive code it added (resolve a helper to the tab whose Indicators hold it, strict `HelperOn`) is kept.
Workaround for the owner: after an install, click each chart tab once.

**Update 2026-09-30 (bridge log, inferred):** D-032's reload command reloads the window's **selected** tab whatever chart it
is routed from: at 00:06 the "reloads" of the hidden 5-minute and Daily tabs each restarted the 2-minute (selected) tab's
helper (it registered three times in one second), and the hidden tabs kept the old build's helper. The 30-second chart
stayed missing for another reason: it runs a strategy, so D-032 skips it. D-054 selects each hidden tab before reloading
it and restores the trader's tab. Whether selecting a tab from code behaves like the click: checked at the first install
with D-054: **verified 2026-09-30, two `-Live` installs** — each hidden tab (2-minute, 5-minute) was selected from
code, reloaded, and its helper registered within about 0.3–1.5 s; the trader's selected tab was put back; `list_charts`
showed every tab `ready` except the strategy chart. Found on the first install: hidden tabs got the last chart ids (the
30-second chart moved from c5 to c3), fixed by assigning ids in tab order before the sweep (second install: order as before).

## P15 Drawing display controls (DC-0, design/ideas/drawing-controls.md): NOT RUN YET

**Status:** skeleton. The probe code (`addon/Probes/AgentBridgeDrawingProbe.cs`) is **unchecked text, never compiled**; the
tables below are empty until a local session runs it. Nothing here is verified.

**Question.** For D-070 tranche B and the border-alpha path: what does NinjaTrader let a bridge-drawn object do?

| # | Question | Candidate (inferred from NinjaTrader's shipped NinjaScript sources, names only) | Decides |
|---|---|---|---|
| Q1 | Which public members do `HorizontalLine`, `Ray`, `Rectangle`, `RegionHighlightY` and their bases have for price marker, z-order, visibility? | `IsPriceMarkerVisible`, `GetPriceMarkersSupported`, `ZOrder`, `ZOrderType`, `IsVisible` | which later questions can be asked at all |
| Q2 | Is the price series one of the panel's chart objects, and at what `ZOrder`? | `ChartControl.ChartPanels[0].ChartObjects` | whether "behind candles" is a number we can reach |
| Q3 | Does setting `ZOrderType` / `ZOrder` after `Draw.*` put a zone under the candles, on **both** render paths? | variants 0-5 on `Rectangle` and `RegionHighlightY` | Z1 (native layer) or Z3 (`UNSUPPORTED`); helper-rendered zones are not approved (D-070) |
| Q4 | Does `HorizontalLine.IsPriceMarkerVisible = false` hide the axis label, and does it survive the bridge's repaint (the Draw call sets it true again)? | cases A-C | the `priceMarker` field and the "set after every Draw" rule |
| Q5 | Do `Ray`, zones and the other drawn kinds have any marker member? | case D | the `UNSUPPORTED` list for `priceMarker` |
| Q6 | Does `Stroke` opacity (4-arg constructor) change a zone's **border** only? **Answered 2026-10-15 through the product (PENDING-TESTS 4a.6): yes, on `OutlineStroke` for both a dated `Rectangle` and a full-width `RegionHighlightY`; `AnchorLineStroke` is only drawn while the object is selected.** Brush-level alpha not compared. | cases 0-3 | closed for the product; the probe case 3 is only a comparison |
| Q7 | Is `IsVisible = false` a usable alternative to removing the object? (comparison only; removal stays the plan) | variant 5 | nothing, unless removal misbehaves |

**Method** (local session; NinjaTrader running with a Sim or Playback chart that has the helper; `screenshot_chart` through the
bridge for evidence; the owner eyeballs and does any F5):

1. Type-check the probe against NinjaTrader's DLLs as a throwaway (copy it next to the AddOn sources in a scratch folder
   for `scripts/typecheck-addon.ps1`; that script compiles only `addon/AddOns/AgentBridge` and the helper, not `addon/Probes`).
   Fix names locally; write what changed below.
2. Copy `AgentBridgeDrawingProbe.cs` into `bin\Custom\AddOns\AgentBridge\` (NinjaTrader closed, or `-Live -Touch` like any
   AddOn file), let it compile. **Delete it after the run** and recompile.
3. For each command write `<bridge folder>\probe-p15.go` with one line `<command> <chartId>` and read
   `probe-p15-<command>.txt`: `dump c1`, then `z c1`, take `screenshot_chart`, `cleanup`; `marker c1`, screenshot, `cleanup`;
   `opacity c1`, screenshot, change the chart background light/dark by hand, screenshot, `cleanup`.
4. Use a chart of at least 50 bars. Do not run it on the host chart of an armed plan.
5. Record the tables below. No order, plan, setting, period or template is touched by the probe; it only draws and removes
   objects tagged `PROBE15_`.

**Pass / fail, and what it means**

| Result | Plan consequence |
|---|---|
| Q3: a variant puts candles over the zone on both paths and the read-back shows the values | Z1: `layer: "behindBars"` is realised by that variant, applied after every Draw like the marker |
| Q3: works on one path only | `behindBars` answers `UNSUPPORTED` for the other zone kind, named in the error |
| Q3: no variant works | Z3: `behindBars` answers `UNSUPPORTED` with this probe as the reason; no helper-rendered zones |
| Q4: false survives a plain repaint | note it, still set after every Draw (cheap) |
| Q4: false is reset by Draw (the source says it is) | the "set after every Draw" rule stands |
| Q4: the label stays although the property reads false | `priceMarker` answers `UNSUPPORTED`; look at how `GetPriceMarkers` is used before giving up |
| Q6: opacity 0 hides the border and the fill stays | `outlineOpacity` maps to `Stroke` opacity on that path |
| Q6: opacity is ignored on a path | `outlineOpacity` needs the brush alpha there, or answers `UNSUPPORTED` for that kind |

**Results** (fill in; mark a line *verified* only when it was observed)

| Item | Result | Evidence (command, file, screenshot) |
|---|---|---|
| NinjaTrader version | | |
| Type-check changes needed | | |
| Q1 members found (per class) | | |
| Q2 price series among chart objects, its ZOrder | | |
| Q3 variant 0 (default) Rectangle / band | | |
| Q3 variant 1 AlwaysDrawnFirst | | |
| Q3 variant 2 Normal, below the lowest | | |
| Q3 variant 3 Normal, -100000 | | |
| Q3 variant 4 AlwaysDrawnLast (control) | | |
| Q3 variant 5 IsVisible=false (control) | | |
| Q4 A default / B set false / C redraw | | |
| Q5 Ray, band, rectangle: marker member? | | |
| Q6 cases 0-3, Rectangle / band, dark and light background | | |

**Verified (observed):** nothing yet.
**Not verified:** everything above.

---

## Playback plan clock (D-057)

**Date:** 2026-09-30/10-01 · NinjaTrader 8.1.8.3 · Playback101 on the Playback connection.
- **Observed (bridge log):** with the old `PlanClock` (`PlaybackOptions` test + `Globals.Now`), plans armed on Playback101
  logged `skipped bar: BAR_BEFORE_ARM` on every 30 s bar; `armedAt` in plans.json was the wall clock. So the old clock
  returned the real clock during Playback (either `PlaybackConnected()` was false or `Globals.Now` is the real time).
- **Verified by reflection (signatures only):** `Connection.PlaybackConnection` is a static property returning a
  `Connection`; `Connection.Now` is an instance `DateTime` property; `Account.Provider` exists.
- **Observed:** `md.Last.Time` and bar times are replay-dated (Sep 22 while the PC clock said Sep 30).
- **To record after the D-057 install:** the `plan clock:` log line names the source that matched the last tick
  (`playback-connection`, `playback-globals` or `playback-tick`): that says which of the two NinjaTrader clocks is replay time.

---

## P16 Can a bridge-drawn rectangle be dragged with the mouse? (2026-10-18, NOT RUN)

**Why:** the owner cannot move rectangles, zones and highlights the bridge draws; his own ARRSYNC notes say a script-owned drawing is read-only
and `IsUserDrawn` is computed with no setter. No one has tested `IsLocked`, `DrawingState` or an owner-less construction. If one works, the
bridge's drawings (and, later, a script-created Advanced Risk Reward, `design/ADVANCED-RR.md`) become mouse-draggable.

**Probe:** `addon/Probes/AgentBridgeDragProbe.cs` (type-checks, 0 errors; never run). Not installed by `install-addon.ps1`.

**Procedure (owner, Sim or Playback chart that has the helper; not the 30-second strategy chart):**
1. NinjaTrader closed: copy the probe into `bin\Custom\AddOns\AgentBridge\`. Start NinjaTrader, F5 in the NinjaScript Editor: must compile clean.
2. Draw ONE rectangle by hand on the test chart. Write `probe-p16.go` (one line `dump c1`) in the bridge folder; read `probe-p16-dump.txt`.
3. `drag c1`; try to drag each of the six PROBE16 rectangles by the mouse; `report c1`. MOVED means the mouse could drag that variant.
4. `cleanup c1`; close NinjaTrader; delete the probe from `bin\Custom`; start, F5 clean.

**Result:** pending. Record here which variants MOVED, the dump rows for the hand rectangle versus an AB_ rectangle, and the NinjaTrader version.
If a variant MOVED: the fix is a one-line property set in `DrawingsHandler.DrawTool`, then a Playback check that a drag is not overwritten by the next repaint.

### P15 / P16 / P17 observed results (2026-10-18, NinjaTrader 8.1.8.3, Playback, 1-minute chart; runner `scripts/run-drawing-probes.ps1`)

**P15 z-order (read from `screenshot_chart`, not from the owner's typed answer, which was "none"; to be confirmed by the bridge's own screenshot after the change):**
Variant 0 (default) and variant 4 (`AlwaysDrawnLast`) cover the candles. Variants 1 (`ZOrderType=AlwaysDrawnFirst`), 2 (`Normal`, `ZOrder=-1`) and 3 (`Normal`, `ZOrder=-100000`) leave the candle bodies unchanged on top of the zone, on both the dated `Rectangle` and the full-width `RegionHighlightY`. Default `ZOrder` of a bridge drawing reads back 30069. Variant 5 (`IsVisible=false`) is hidden. All setters returned ok.

**P16 drag (probe report, owner's mouse):** a bridge `Rectangle` has `IsUserDrawn=False` and `IsLocked=True` by default (right-click menu shows Lock ticked; Send To Back and Bring To Front are greyed). **Setting `IsLocked=false` makes it draggable**: variants 1, 2 and 3 MOVED; variants 0 and 5 (locked) did not. `DrawingState` and `IsSelected` changes were not needed. Variant 4 (owner-less) was not in the helper's list (not judged). A hand-drawn rectangle shows Send To Back enabled in the menu.

**P17 toolbar:** FAILED to run: `InvalidOperationException: the calling thread cannot access this object` (Window.GetWindow was called off the UI thread). Fixed in the probe (everything runs inside the chart's dispatcher); needs one rerun.

**P17 second run (2026-10-18, after the thread fix):** the chart window's toolbar is a WPF `ToolBar 'PART_ToolBar'` (1130x22, one `Border`, one `DockPanel` with 3 children) whose `ToolBarPanel 'PART_ToolBarPanel'` is its ItemsPanel. Adding a button to the panel throws `Cannot explicitly modify Children collection of Panel used as ItemsPanel`; the ToolBar itself is not an editable ItemsControl (its `ItemsSource` is set). No button was added. Next step: the probe now has `items` (what the bound list is and what is in it) and `add` also tries the bound list when it is a writable `IList`; rerun `run-drawing-probes.ps1 -Only p17`. If the list is not writable, the toggle stays an indicator setting.

**P17 third attempt (planned, same day):** the owner pointed out that third-party indicators (an "IndicatorManager", Bell TPO) show a button in that same icon row, so it is possible. The probe's `add` now has a second route after the bound-list attempt: insert a button, docked right, into the `DockPanel` that is a child of `PART_ToolBar`'s `Border` (a Panel that is not the ToolBar's ItemsPanel). Not run yet.

**P17 result (2026-10-18, third run): VERIFIED.** `PART_ToolBar` is a WPF `ToolBar` whose `ItemsSource` is an `ObservableCollection<object>` (`IList`, not fixed-size, not read-only; 13 items: instrument and interval selectors, menus, zoom, crosshair, data box, Chart Trader, data series, indicators, strategies, properties). `items.Add(button)` through that list put a "P17" button at the right end of the icon row; the owner saw it. The `DockPanel` route was not needed. The probe's remove failed: the button's visual parent is the toolbar's ItemsPanel, which cannot be edited; it must be removed from the bound list (probe fixed). The leftover P17 button disappears when the chart window closes.
**Consequence:** LF Candles Front adds its own "CF" button this way (one per chart window).

