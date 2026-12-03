# Drawing controls: hide/show, layer, price markers, border transparency

**Status:** plan, 2026-10-15. Scope decided by the owner the same day (D-070, Q1-Q5 in §7). Nothing built. No NinjaScript was compiled here.
**Source:** the owner's drawing-limitations handoff of 2026-10-12: four gaps seen through the `nt8` connector.
**Labels:** *verified-source* = read in this repo's code today. *inferred-NT* = member name read in NinjaTrader's shipped
NinjaScript sources (`bin\Custom\DrawingTools`; names only, nothing copied). *unknown* = needs probe P15.

---

## 1. Answer first

- All four gaps are **bridge gaps, not proven NinjaTrader limits**. Two (hide/show, border alpha) need no new native
  capability. Two (price marker, z-order) have a named native candidate that must be probed.
- The bridge paints agent drawings itself, per chart, from its own store. That makes **per-chart overrides cheap**:
  the "shared object" is a store record, not an NT global drawing.
- Ship in two tranches: **A = hide/show + border alpha**, **B = price marker + layer** (after probe P15).
- **Hiding touches money:** plans and alerts read levels from the store, so a hidden zone still drives them. Owner call (Q2).

## 2. What is known

| Fact | Label |
|---|---|
| Agent drawings live in `drawings.json`; `Paint` rebuilds each chart's `AB_` objects from the store and removes any `AB_` tag not in the wanted set | verified-source (`DrawingsHandler.Paint`) |
| Bridge never uses NT global drawings (`isGlobal` false); "scope" is a store field (`chart` = instrument+period, `instrument`) | verified-source |
| `chartId` is a per-session counter: new ids after workspace reopen, same id across a period change (P3) | verified (P3) |
| Plan levels and level alerts read `store.ForChart(key)` (`LevelsOnChart`, `AgentDrawingExists`), not what is painted | verified-source |
| Style colour is validated twice (Zod and `DrawingStyle.ParseColor`, `^#[0-9A-Fa-f]{6}$`); `MakeBrush` would accept 8 digits. That is why `#4032CD32` was rejected | verified-source |
| Full-width zones are `RegionHighlightY` (border = `AnchorLineStroke`); dated zones are `Rectangle` (border = `OutlineStroke`). Two render paths | verified-source |
| `Stroke` has a 4-arg constructor with opacity (used for hand drawings today) | verified-source (signature only) |
| `drawings.json`: `FromStore`, `DrawingStyle.Apply` and the patch body use fixed `EnsureOnly` lists; version must be 1; an invalid file is **renamed** `drawings.corrupt-<ts>.json` and an empty store is used (then `Paint` removes every painted zone) | verified-source |
| `HorizontalLine.IsPriceMarkerVisible` is a public settable bool; `Draw.HorizontalLine` sets it `true` after every creation, so every repaint resets it | inferred-NT |
| No price-marker member found on `Ray`, `Rectangle`, `RegionHighlightY` | inferred-NT (probe confirms) |
| Drawing tools have `IsVisible`, `ZOrder`, `ZOrderType` (`DrawingToolZOrder.Normal` / `AlwaysDrawnFirst`); region highlights default to `AlwaysDrawnFirst` | inferred-NT |
| Where the **candle series** sits in that ordering, and whether setting `ZOrder` puts a zone under candles | **unknown** |
| `PaintPriceMarkers = false` in the helper is the indicator's own plots; **not** evidence about drawings | note |

## 3. Design per feature

### 3.1 Hide / show (tranche A)

- **Mechanism: omit from paint, keep in store.** `wanted = store.ForChart(key).Where(effectively visible)`; the existing
  stale-removal then deletes the object on that chart only. Identity, geometry, style, scope stay in the store. Show =
  paint again. No NT API needed; restores after F5/restart for free.
- **Model:** `display: { visible: true, priceMarker: true, layer: "default" }` on the drawing, plus
  `overrides: { "<instrument>|<period>": { visible?, priceMarker?, layer? } }`. Effective = override ?? drawing value.
  `inherit` removes the override.
- **Override key = chart key (instrument + period), not `chartId`.** `chartId` is per-session, so an override keyed by it
  would be lost on restart. The store already keys by chart key. Trade-off: two charts of the same instrument+period share
  an override; a chart whose period changes leaves it behind (same as `scope: chart` today). Responses report
  `appliedTo: { chartKey, chartIds[] }` so sharing is visible. (Q1)
- **Kinds:** every agent kind except `riskReward` (answers `UNSUPPORTED`). Hand and indicator drawings are out of v1 (Q3).
- **Alt considered:** set `IsVisible = false` on the object. Keeps the object, but its persistence and effect on hit
  testing are unknown. Compare in P15 only; not the plan of record.

### 3.2 Border transparency (tranche A)

- New `style.outlineOpacity`, integer 0-100, same scale as `opacity`; default 100 (= today's look). Missing in old stores = 100.
- **Not** 8-digit hex: `#AARRGGBB` (WPF) and `#RRGGBBAA` (CSS) are ambiguous. The colour error text becomes
  "a 6-digit colour like #808080; set transparency with style.outlineOpacity".
- Apply on both paths: `AnchorLineStroke` (full-width) and `OutlineStroke` (dated), through the 4-arg `Stroke`. Applies to
  shape kinds with an outline; lines keep `opacity` as stroke opacity today (unchanged).
- Fill (`opacity`) and border change independently; patching one never rewrites the other.

### 3.3 Horizontal-line price marker (tranche B)

- `display.priceMarker` on `hline` only; set `IsPriceMarkerVisible` **after** each `Draw.HorizontalLine` (it is reset to
  true by the Draw call). `hray` and zones answer `UNSUPPORTED` unless P15 finds a member.
- Per-chart: each chart's helper draws its own object, so a 30-second override is just `overrides["MNQ 12-26|30 Second"]`.
- "Global" is explicit in the tool: **this drawing on every chart**, or **a filter** (e.g. all agent hlines of an
  instrument). A chart-wide NT setting that also hits unrelated objects is **never** used; asking for it is `UNSUPPORTED`.
- The 30-second chart's period, parameters and template are not touched (no control route is called).

### 3.4 Layer / z-order (tranche B)

- `display.layer`: `"behindBars"` | `"default"` (not a free integer: bar ordering is not a number we can verify).
- **Candidate Z1:** set `ZOrderType` / `ZOrder` on the drawn object after `Draw.*`. Pass/fail by screenshot: candle bodies
  and wicks above the zone on **both** render paths.
- **If Z1 fails:** Z3 = ship `UNSUPPORTED` with the limitation documented (owner, Q4). Z2 (the helper renders zones itself
  in `OnRender`: a different object model, not a `DrawObject`) is **not approved**. The handoff accepts an explicit
  limitation over a silent no-op.
- Order among drawings vs order vs candles are documented separately; per-chart override reorders only that chart.

## 4. Cross-cutting

1. **Persistence compatibility first.** Before any writer ships, a build must tolerate unknown optional keys and the first
   write must copy `drawings.json` to `drawings.pre-display.json`. Otherwise a rollback quarantines the store and `Paint`
   erases the owner's MNQ zones from the charts (recoverable by renaming the file back; document that).
2. **Plans and alerts (money).** Hidden does not change levels. **Decided (Q2, option A):** hiding is allowed; the
   response lists `affectedPlans` / `affectedAlerts` and plan/alert reads flag `levelHidden`, so nothing is invisible by
   accident. (Refusing, or allowing silently, were rejected.)
3. **Counts.** `Count()` counts painted objects. Add `agentHidden` (additive) so chart state is not misleading.
   `list_drawings` always lists hidden drawings with their `display` and overrides.
4. **Surface.** One new tool, `set_drawing_display { tags | filter, visible?, priceMarker?, layer?, onChart? }` (modelled
   on `delete_drawings` incl. `dryRun`). `outlineOpacity` rides in `style` of `draw_zone` / `draw_tool` / `update_drawing`;
   hand-drawing patches keep rejecting it (D-024 subset). Not an execution tool: Rule 3 is unaffected, it stays out of
   `OrderGateway`, no profile gains an order power.
5. **Touch list for a new tool:** `mcp-server/src/tools/drawings.ts`, fake bridge, `tool-phrases.json` + Avatar tests,
   `forbidden-tools.test.ts`, profile lists, TOOLS.md numbering, API.md §5.5, GUIDE.md, goldens, shared vectors,
   ACCEPTANCE.md.
6. **Events.** `drawing.changed` with action `visibility` / `display`, so a watcher sees hide/show.
7. **Exclusions.** `riskReward` (agent or protected user kinds, D-061), indicator drawings, order/position markers,
   hand drawings (unless Q3 says otherwise).

## 5. Proposed tasks (renumber into BUILD-PLAN when accepted)

| Task | Runs on | Depends | Does | Done when |
|---|---|---|---|---|
| **DC-0** Probe P15 (**probe code written 2026-10-15, not compiled, not run**: `addon/Probes/AgentBridgeDrawingProbe.cs`, tables in PROBES.md section P15) | PC (Sim, market closed ok, no orders) | none | 1 reflection dump of public members on `HorizontalLine`, `Ray`, `Rectangle`, `RegionHighlightY`, `DrawingTool`, `ChartObject`. 2 Z matrix (`AlwaysDrawnFirst`, `Normal`+`ZOrder` below min, `IsVisible`) on both zone paths, `screenshot_chart` each. 3 `IsPriceMarkerVisible` false: survives repaint, F5, second chart. 4 Stroke opacity 0/50/100 on light/dark/over candles, both paths. Fill §P15 | PROBES §P15 filled; Z1/Z2/Z3 and marker mechanism chosen |
| **DC-1** Store + schema | cloud | none (tranche A); P15 for B fields | tolerant reader + backup; `display`, `overrides`, `outlineOpacity`; validation; `ToJson`; effective-visibility function; goldens and vectors | `dotnet test` new rules green; old `drawings.json` loads unchanged. **DONE 2026-10-15, see below** |
| **DC-2** Wire, MCP, fake | cloud | DC-1 | `set_drawing_display`, schema fields, docs, phrases, guards | `npm test` and fake contract green. **DONE 2026-10-15, see below** |
| **DC-3** AddOn paint | PC | DC-1, DC-2 (A); DC-0 (B) | paint filter, border opacity, marker after Draw, layer per P15, hidden counts, events; install `-Live` | compiles in NT; contract phase 2 green. **Written, type-checked, installed 2026-10-15; layer gated; see below** |
| **DC-4** Plan/alert flags | cloud + PC | DC-1 | `levelHidden`, `affectedPlans`, `affectedAlerts` (option A, D-070). **Core and MCP DONE 2026-10-15; the AddOn call sites are DC-3, see below** | tests for plan and alert reads |
| **DC-5** Walk-through | PC (owner eyeballs) | DC-3 | the matrix in §6 | evidence recorded in ACCEPTANCE |

### DC-1 as built (2026-10-15, core only, not compiled in NinjaTrader)

- `drawings.json` is **version 2**; version 1 still loads. `Load` copies a version-1 file once to
  `drawings.pre-display.json` before the first save. Unknown keys (file, drawing, style, display) are ignored; wrong types
  in known keys, or a version above 2, still quarantine the file.
- `Drawing.Display` (`visible`, `priceMarker`, `layer`, `overrides` keyed `instrument|period`), `Drawing.IsShownOn(chart)`
  (scope **and** effective visibility; `ShowsOn` is unchanged, so plan and alert levels keep reading hidden drawings).
- `DrawingStore.SetDisplay` = the core of `set_drawing_display`: tags or agent filter, `visible` / `priceMarker` / `layer`
  (`"inherit"` needs `onChart`), `dryRun`, all-or-nothing, idempotent. Setting the drawing's own value clears that
  property's per-chart overrides and reports `clearedOverrides`. `riskReward` and `priceMarker` on non-`hline` answer
  `UNSUPPORTED`; hand drawings `UNSUPPORTED`; indicator drawings `INDICATOR_DRAWING`.
- `style.outlineOpacity` (0-100, default 100) for `zone`, `rectangle`, `ellipse`, `triangle`, `regionX` only; hand-drawing
  patches still reject it. The colour error now points to `outlineOpacity` / `opacity`.
- Goldens: `drawings`, `drawing-created` (additive `display`, `outlineOpacity`) and new `drawing-display`.
- Evidence: `dotnet test core/tests` 1468 passed; `npm test` (mcp-server) 1127 passed, unchanged.
- **Not done (DC-2/DC-3):** the tool, Zod/fake/docs, painting, plan/alert flags, `Count()` hidden count, `appliedTo.chartIds`.
- **Layer and marker are stored and validated now but unrealized until P15 and DC-3**; the AddOn must answer
  `UNSUPPORTED` for a layer it cannot apply rather than accept it silently.

### DC-2 as built (2026-10-15, no NinjaScript compiled)

- Tool `set_drawing_display` (annotations: not destructive, idempotent; standard 41, trader 52, observer unchanged at 28;
  not in the observer allow-list). Route `POST /v1/drawings/display` added to `Routes.All` and API.md §10; the AddOn has no
  handler yet, so the real bridge answers `501 UNSUPPORTED` "Not implemented yet" until DC-3.
- Zod: `style.outlineOpacity` (0-100); colour message points to `opacity` / `outlineOpacity`.
- Fake bridge: `display` on every agent drawing, `setDisplay` mirroring core `SetDisplay`, `outlineOpacity` rules.
- Shared create vectors: 7 new cases (core and fake read the same file). New golden `drawing-display` (from DC-1).
- Docs: API.md §5.5, §8, §10; TOOLS.md (table, tool 17c, annotation row, counts); GUIDE.md row marked "not yet on the
  real bridge"; mcp-server README count; phrases (`set_drawing_display`, C# and JSON).
- Contract tests (fake and real): outlineOpacity round trip, hide on one chart / inherit / show; a real bridge that
  predates DC-3 is reported and skipped, never counted as a pass of the feature.
- Evidence: `npm test` unit 1148 passed; fake contract 78 passed; `dotnet test core/tests` 1478 passed (route guard now 52).
- **Not done:** the plan/alert `levelHidden` flags (DC-4), painting and the AddOn handler (DC-3), `chartIds` in `appliedTo`.

### DC-4 as built (2026-10-15, core and MCP only, no NinjaScript compiled)

- Core `DrawingUsage` (pure): `RefsIn(json)` finds drawing levels in a plan's or alert's **wire JSON** (an object with a
  string `drawing` plus `edge` or `fibLevel`), skipping bridge output (`lastCheck`, `result`, `hostChart`, `timing`,
  `actions`, `history`, `chart`); `ReadsFrom(plan | alert)` = the chart the level is read from; `HiddenOn`; `Annotate`
  (adds `levelHidden: true` + `hiddenLevels: [{ drawing, path }]` only while hidden); `AffectedPlans` (open plans) and
  `AffectedAlerts` (active alerts). `DisplayResult.ToJson(affectedPlans, affectedAlerts)` always carries both lists.
- "Hidden" means hidden **on the chart that plan or alert reads from** (a plan: its recorded host chart; an alert: the
  alert's chart instrument and period; no recorded chart: the drawing's own value). A hand drawing is never flagged.
- MCP: output schemas allow `levelHidden` / `hiddenLevels` on plans and alerts; the tool description tells the agent;
  the fake annotates `get_plan`, `list_plans`, `list_alerts` and the plan/alert answers of its routes, and answers
  `affectedPlans` / `affectedAlerts` (dry run: where it would be). The fake's trade routes (`arm_plan`, …) do not annotate.
- Evidence: `dotnet test core/tests` 1489 passed (10 new in `DrawingUsageTests`); `npm test` 1150; fake contract 78.
- **DC-3 must:** in the AddOn's plan and alert handlers call `DrawingUsage.AnnotatePlan` / `AnnotateAlert` (with the
  drawing store's `Find`) on every plan and alert it puts on the wire, and in the `/v1/drawings/display` handler pass
  `AffectedPlans` / `AffectedAlerts` to `DisplayResult.ToJson`. Until then the real bridge has no display route.

### DC-3 as built (2026-10-15)

- `DrawingsHandler.SetDisplay` (route `POST /v1/drawings/display` in `BridgeHost`): core `SetDisplay`, save, repaint every
  ready chart, `drawing.changed` events, `affectedPlans` / `affectedAlerts` through `DrawingUsage`, `appliedTo.chartIds`.
- Painter: `Paint` draws only drawings shown on that chart (`IsShownOn`), so hiding is the existing stale removal; border
  opacity through the 4-argument `Stroke` on `AnchorLineStroke` (full-width) and `OutlineStroke` (dated and shapes);
  `IsPriceMarkerVisible` set after every `Draw.HorizontalLine`; `PlansHandler` and `AlertsHandler` reads go through
  `DrawingsHandler.AnnotatePlan` / `AnnotateAlert`.
- **Layer is written but switched off:** `DrawingsHandler.LayerVerified = false`; `behindBars` answers `UNSUPPORTED`
  (`details.probe: P15`). The code under it is the probe's variant 2, a candidate. Turn it on only with P15 evidence.
- **Verified:** `scripts/typecheck-addon.ps1` 0 errors against this PC's NinjaTrader DLLs, for the AddOn with DC-3 and
  for the probe; core 1489, npm 1150, fake contract 78. **Installed** with NinjaTrader closed (`install-addon.ps1`);
  MCP server rebuilt (`mcp-server/dist`). **Not verified:** anything running inside NinjaTrader, the visible result of
  every item (PENDING-TESTS 4a), and the `IsPriceMarkerVisible` and `Stroke` opacity behaviour on screen.
- **Run inside NinjaTrader 2026-10-15 (PENDING-TESTS 4a):** hide/show, per-chart override, border opacity (both zone
  paths), plan and alert flags, and the `behindBars` refusal behaved as designed by screenshot or answer. Found and fixed:
  full-width zones draw their border with `OutlineStroke`, not `AnchorLineStroke` (so width and dash of full-width zones were
  never applied before; they are now). **Price marker:** the property reads back false (log); the screenshot cannot show axis
  markers, so the owner confirmed on his screen that the label disappears with `priceMarker: false` and returns with `true`. Layer: still refused (P15).
- **Not done:** chart state `agentHidden` count; plan/alert flags on the arm and trade answers; P15 for layer.

Tranche A (DC-1 to DC-3 without marker/layer) can start before P15 finishes; only the stroke-opacity probe step gates it.

## 6. Acceptance matrix (maps the handoff's criteria)

Charts: two MNQ charts of one period, one MNQ 30-second chart, one unrelated instrument. Standard profile (no execution
tools). Zones as in the handoff's regression context (<= 50 pts, pale yellow, 8 % fill, dim border); bounds unchanged.

| Check | Expected |
|---|---|
| Hide drawing-level, then show | gone on all eligible charts, back with same tag, geometry, style, scope |
| Hide on the 30s chart only; remove override | others stay visible; inherited state returns |
| Repeat each call | same result, no error |
| F5 and NT restart while hidden | still hidden; `list_drawings` still lists it |
| Border 0 / 50 / 100 over light and dark | fill unchanged; border gone / blended / as today; verified by screenshot |
| Old six-digit colours | behave as before; restore by patching previous values |
| Marker off on hline, 30s only | line stays at the same price; marker gone there only |
| `hray` or zone marker request | `UNSUPPORTED`, nothing changed |
| Layer behind bars (both zone paths) | candles above zone, screenshot; or documented `UNSUPPORTED` |
| Unrelated instrument, hand drawings, indicator objects, risk-reward | untouched |
| Armed plan on a hidden level | behaves per Q2 and is reported in the response |

## 7. Owner answers (2026-10-15)

- **Q1 Override key:** chart key (instrument + period).
- **Q2 Hidden levels:** A, allow and flag affected plans and alerts.
- **Q3 Hand drawings:** out of v1.
- **Q4 No native way behind candles:** accept `UNSUPPORTED`; helper-rendered zones not approved.
- **Q5 Layer values:** `behindBars | default` only.

## 8. Decisions

Recorded as **D-070** in DECISIONS.md: store-property visibility with chart-key overrides; `outlineOpacity` 0-100 and no
8-digit hex; per-object price marker, `hline` only; `behindBars | default` with `UNSUPPORTED` fallback; plans and alerts
keep reading the store and hidden levels are flagged; no execution power added.

## 9. Not verified

Everything marked inferred-NT or unknown above; that a stroke-opacity change renders as intended on both paths; that the
new tool needs no extra profile entry; the downgrade behaviour beyond reading the loader code. No code was compiled.
