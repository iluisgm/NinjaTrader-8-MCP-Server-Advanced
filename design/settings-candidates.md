# Settings candidates (T-054, parts 1 and 2)

**Status 2026-09-29:** part 1 = what NinjaTrader exposes to code, read by reflection from `NinjaTrader.Core.dll` on disk
(names and types only; no value was read; the running NinjaTrader was not touched). Part 2 = the `Config.xml` / `UI.xml`
element paths and hot keys, read from **copies made while NinjaTrader was closed** (done 2026-09-29, below). Whether setting a value through code takes effect live and is saved: **not verified** (reflection proves
signatures, never behaviour, RULE 2). Settings about logins, links to brokers and share services are left out on
purpose (RULE 3).

**The owner picks the allow-list (T-055).** Claude's proposal (safety first): only cosmetic and informational options
are candidates; anything that can change how orders, positions, strategies or market data behave is **never** on the
agent's list.

## Proposal: candidates (cosmetic / informational)

| path | type | what it is |
|---|---|---|
| `Globals.GeneralOptions.ShowToolTips` | bool | tooltips on or off |
| `Globals.GeneralOptions.Skin` | string | the platform skin |
| `Globals.GeneralOptions.ConfirmWindowClose` | bool | ask before closing a window |
| `Globals.GeneralOptions.IsLayoutDockingEnabled` | bool | window docking |
| `Globals.GeneralOptions.TabRespositioningImmediate` | bool | tab moves |
| `Globals.GeneralOptions.SoundPlayConsecutively` | bool | queue sounds instead of overlapping |
| `Globals.GeneralOptions.SoundAnnouncement` … `SoundTargetFilled` | string (file) | the sound per event (announcement, connected, order filled, stop filled, …) |
| `Globals.GeneralOptions.LogsMaintainedDays` | int | how long NinjaTrader keeps its own logs |
| `Globals.GeneralOptions.IsGlobalDrawingObjectsAcrossWorkspaces` | bool | global drawings shared across workspaces |
| `Globals.GeneralOptions.ReopenWorkspaces`, `RecoveryWorkspaces`, `ShowDefaultWorkspaces` | bool / int | workspace behaviour |

## Proposal: never (order, position, strategy, data or safety behaviour)

| path | type | why never |
|---|---|---|
| `Globals.TradingOptions.AutoClosePosition`, `AutoClosePositionTime`, `AutoClosePositionAllInstruments`, `AutoClosePositionInstruments` | bool / time / list | **NinjaTrader closes positions at a time by itself.** A money safety setting: the trader's own. (Relevant to "exit everything at 16:00", D-048: the trader can use it directly.) |
| `Globals.TradingOptions.ConfirmOrderPlacement`, `IsGlobalSimulationMode`, `StartInGlobalSimulationMode`, `SimulatorEnforce*`, `LocalOcoCancelBehavior`, `PositionCloseWaitMilliSeconds`, `RealizedPnlIncludesCommissions`, `UseLastPrice4ProfitLossCalc` | various | order entry, simulation mode, OCO and P&L behaviour |
| `Globals.StrategiesOptions.*` (`UseServerAtm`, `ModifyInnerBracket`, `CancelEntriesOnStrategyDisable`, `CancelExitsOnStrategyDisable`, restart attempts, …) | various | ATM and strategy order behaviour |
| `Globals.AtiOptions.*` (`IsAtiEnabled`, `ServerPort`, …) | various | **NinjaTrader's external order-entry interface** (ATI) |
| `Globals.MarketDataOptions.*` (`GetDataFromServer`, `RecordForPlayback`, `IsTickReplayEnabled`, `FilterBadTicks`, `GlobalMergePolicy`, …) | various | what data charts and plans see |
| `Globals.GeneralOptions.TimeZoneInfo`, `Language`, culture settings | various | changes every time and number the bridge reads |
| `Globals.GeneralOptions.MailFrom`, `MailAlertMessagesTo`, `ShareServices` | string / list | e-mail and share services (addresses, logins) |
| `Globals.RmsOptions`, `ServerOptions`, `AdminOptions`, every broker link option class | various | risk, server, admin and broker link settings (logins) |

## Part 2: `Config.xml` / `UI.xml` element paths and hot keys

**2026-09-29**, from copies made with NinjaTrader closed, outside the repo, deleted after. A throwaway script printed
element paths and a value **type** only (no value was printed). Every subtree about broker links, logins, keys, mail,
share services or the platform's server was skipped and is not listed here. Paths below are relative to the file's
root element `NinjaTrader`. Type = what the text looks like (`bool`, `int`, `decimal`, `string`, `empty`).

### `Config.xml`: the Tools > Options pages

Each options page is one element `<Page>/<Page>/<Option>`, the same names as the `Globals.*Options` properties in part 1.
So the file and the code agree (*inferred* from names; not checked by changing a value).

| path | type | proposal |
|---|---|---|
| `GeneralOptions/GeneralOptions/ShowToolTips`, `ConfirmWindowClose`, `ShowDefaultWorkspaces`, `ReopenWorkspaces`, `IsGlobalDrawingObjectsAcrossWorkspaces`, `IsGlobalLinkButtonEnabled`, `SoundPlayConsecutively` | bool | candidate |
| `GeneralOptions/GeneralOptions/Skin` | string | candidate |
| `GeneralOptions/GeneralOptions/RecoveryWorkspaces`, `LogsMaintainedDays`, `SoundVolumeSerialize` | int | candidate |
| `GeneralOptions/GeneralOptions/SoundAnnouncement`, `SoundConnected`, `SoundCompiledSuccessfully`, `SoundOrderFilled`, `SoundOrderPending`, `SoundOrderCanceled`, `SoundStopFilled`, `SoundTargetFilled`, `SoundAutoBreakeven`, `SoundAutoChase`, `SoundAutoTrail`, `SoundReversing` | string (file) | candidate |
| `GeneralOptions/GeneralOptions/BrushUpPrimarySerialize`, `BrushUpSecondarySerialize`, `BrushDownPrimarySerialize`, `BrushDownSecondarySerialize` (+ `…Ko` variants) | string (colour) | candidate |
| `Backup/IsBackupReminderActive`, `Backup/ScheduleInterval`, `Backup/ConfigFile`, `ChartData`, `Database`, `LogsTraces`, `MarketReplay`, `NinjaScript`, `Templates`, `Workspaces` | bool / string | candidate (what NinjaTrader's own backup includes) |
| `GeneralOptions/GeneralOptions/Language`, `CurrentUICultureSerializable`, `TimeZoneInfoSerializable`, `PerformanceMetrics`, `PromptLanguageWarningForBasicEntry` | string / empty | never (times, numbers, language the bridge reads) |
| `TradingOptions/TradingOptions/*` (`AutoClosePosition`, `AutoClosePositionTime`, `AutoClosePositionAllInstruments`, `AutoClosePositionInstrumentsSerializable`, `IsGlobalSimulationMode`, `StartInGlobalSimulationMode`, `ConfirmOrderPlacement`, `LocalOcoCancelBehavior`, `PositionCloseWaitMilliSeconds`, `SimulatorEnforceImmediateFills`, `SimulatorEnforcePartialFills`, `RealizedPnlIncludesCommissions`, `UseLastPrice4ProfitLossCalc`, `SimulationColorSerialize`, `IsBuySellFlippedSerialize`) | various | **never** (orders, positions, P&L; `IsBuySellFlippedSerialize` swaps the Buy and Sell buttons) |
| `StrategiesOptions/StrategiesOptions/*` (`ModifyInnerBracket`, `ModifyNearestBracket`, `CancelEntriesOnStrategyDisable`, `CancelExitsOnStrategyDisable`, `NumberRestartAttempts`, `RestartsWithinMinutes`, `DisconnectDelaySeconds`, `NoAlertStrategySetting`, `UseLastPrice4AutoTrail`, `SimulatedOrderAsYellow`) | various | **never** |
| `AtiOptions/AtiOptions/*` (`IsAtiEnabled`, `IgnoreDuplicateOifFiles`, `TradeStation*`) | various | **never** (external order entry) |
| `MarketDataOptions/MarketDataOptions/*` (`AutoSubscribe`, `FilterBadTicks`, `FilterBadTicksPercent`, `GlobalMergePolicy`, `IsTickReplayEnabled`, `RecordForPlayback`, `SaveDataAsHistorical`, `AdjustFor*`, `DownloadCotData`) | various | **never** (what charts and plans see) |
| `ConnectOptions/<link>Options/*` (one element per broker or data link, incl. the simulator and playback) | various | **never**; login fields skipped, not read |
| `AddOnRegistry`, `References`, `SALogLimit`, `LastPedsl`, machine ids | various | never (platform internals) |

### `UI.xml`: hot keys

Six groups under `HotKeys/<Group>/<Group>/<Action>Serialize`; each value is a key gesture as text (shape
`Mod+Mod+Key`, or empty = no key). Live API (*inferred*, reflection on `NinjaTrader.Gui.dll`, signatures only):
static `NinjaTrader.Gui.HotKeys.HotKeysManager.ChartHotKeys`, `.GlobalHotKeys`, `.MarketAnalyzerHotKeys`,
`.NinjaScriptEditorHotKeys`, `.OrderEntryHotKeys`, `.SuperDomHotKeys`, `.AllHotKeys`, `.IsHotKeyManagerOpen`.

| group | entries (path `HotKeys/<group>/<group>/<name>Serialize`) | proposal |
|---|---|---|
| `ChartHotKeys` (72) | drawing tools (`Line`, `Ray`, `HorizontalLine`, `FibonacciRetracement`, `Rectangle`, `Text`, … and `DrawingToolHotKeys/DrawingToolHotKey/{FullTypeName, KeyGestureSerialize}` for added tools), view (`ZoomIn`, `ZoomOut`, `BarSpacing±`, `BarWidth±`, `Crosshair*`, `SnapMode*`, `ShowDataBox`, `ShowIndicators`, `ShowScrollBar`, `AutoScaleAndReturn`, `SaveChartImage`), and actions (`ReloadNinjaScript`, `ReloadHistoricalData`, `RemoveDrawingObjects`, `HideDrawingObjects`, `Alerts`, `EnableAllAlerts`, `DisableAllAlerts`, `ShowChartTrader`, `ShowChartTraderHidden`, `CyclePlotExecutions`, `Strategies`) | never (below) |
| `GlobalHotKeys` (48) | tabs and workspaces, `New…` window openers, `Open…` tools, templates, `Find`/`Replace`/`Print`/`Export`/`Share`, **`CancelAllOrders`, `FlattenEverything`** | **never** |
| `OrderEntryHotKeys` (23) | `BuyMarket`, `SellMarket`, `BuyAsk`, `BuyBid`, `SellAsk`, `SellBid`, `ClosePosition`, `Reverse`, `CancelLastOrder`, `ModifyLastOrder2Fill`, `Breakeven*`, `CloseAtmStrategy`, order-type modifiers, `CustomOrders`, `CustomQuantities` | **never** |
| `SuperDomHotKeys` (5), `MarketAnalyzerHotKeys` (10), `NinjaScriptEditorHotKeys` (17) | view, reload, compile, editor keys | never |

**Claude's proposal for hot keys: none on the agent's list.** Changing a hot key does not act by itself, but a new key
can take a key the trader already presses, and some actions (`ReloadNinjaScript` recompiles and so disarms every armed
plan; `CancelAllOrders`, `FlattenEverything`, order entry) must stay exactly where the trader put them. If the owner
wants some, the drawing-tool keys in `ChartHotKeys` are the least risky.

### `UI.xml`: the rest (not settings)

Window sizes (`WindowSizes/*`), property-grid open/closed states per NinjaScript type (`PropertyGridCategoryStates/*`),
column widths and row heights, recent folders / colours / instruments, last used instrument per window, "do not show
again" flags, Time & Sales and Strategies-grid layout, interval lists. These are UI memory that NinjaTrader rewrites on
close, not Options; none is a candidate. (Several entries are named after third-party NinjaScript types; not listed.)
