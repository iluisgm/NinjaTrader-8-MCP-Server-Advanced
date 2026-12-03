# Advanced Risk Reward: can the bridge create it? (investigation, 2026-10-18)

Status: **investigation only. Decision 2026-10-18: no creation code. The owner places the tool by hand; the agent edits its prices (`update_drawing` hand path). Draggability of script drawings: probe P16.** Verified = read from the owner's own source files on this PC. Inferred = not run.
No vendor code is copied here (RULE 1/4); the class is the owner's own tool.

## What exists (verified, source read)
- Class `NinjaTrader.NinjaScript.DrawingTools.AdvancedRiskReward_LuisGarrido : DrawingTool`, display name "Advanced Risk Reward V1 By Luis Garrido",
  compiled into `NinjaTrader.Custom` (file `bin/Custom/DrawingTools/`).
- Three anchors (`EntryAnchor`, `RiskAnchor`, `RewardAnchor`), mouse-driven build state (`DrawingState.Building`), many display and Chart Trader
  options (auto order quantity, flip, partial stops).
- The drawing itself submits no orders. The strategy `ARRSYNC` finds it with `DrawObjects`, reads its accessors and places and moves the
  live stop from it. So any change to its anchors moves the live stop while ARRSYNC runs.

## Why the connector cannot create it today (verified from bridge source)
- `mcp-server/src/tools/drawings.ts` (`draw_tool` enum) and `core/src/Drawings/ToolKinds.cs` list 14 built-in kinds; there is no custom kind.
- `addon/AddOns/AgentBridge/DrawingsHandler.cs` maps `riskReward` to NinjaTrader's built-in `Draw.RiskReward` (2 anchors + ratio). It is a different drawing.

## The blocker (verified from ARRSYNC's own comments, ARRSYNC.cs near "Drops a fresh AdvancedRiskReward tool")
The owner already tried to create this tool from code. His recorded result: a tool placed by `Draw.*` is **owned by the script and NinjaTrader makes
script-owned drawings read-only: the anchors will not drag**, so the stop cannot be moved and the trade cannot be sized by hand. `IsUserDrawn` is
computed with no setter. Invoking `NewDrawingToolCommand` directly was refused. "Both routes are closed." What remains is the chart hotkey, where the
trader draws the tool himself (then it is his, draggable).

Consequence for the bridge (inferred, same mechanism): a bridge-created Advanced Risk Reward would be a **read-only, bridge-owned** drawing.
- Luis could not drag its entry, stop or target. He could only ask the agent to replace it.
- If ARRSYNC runs on that chart it would still find it and drive the live stop from anchors the agent chose.
- It could not be used the way he normally uses it (draw, drag, size).

Not verified: whether a read-only instance can be created by constructing the class and adding it to the chart's draw objects, and whether it
shows the same buttons. No NinjaTrader session was run.

## Options (for the owner)
1. **Do not build.** Keep telling the agent to say "place it yourself" and offer a plain line or zone. Zero risk to the live stop.
2. **Build a read-only creation** with the safeguards below. Useful as a visual or plan marker only.
3. **Hotkey helper** (what ARRSYNC's spawn button does): arm the tool with the chart hotkey so Luis draws it. Needs a desktop keystroke; outside the
   bridge's design (no focus-stealing keystrokes).

Safeguards if option 2: tag-based dedupe; explicit `UNSUPPORTED_DRAWING` error when the class is missing; never fall back to `riskReward`; refuse when
ARRSYNC holds a position unless the owner says otherwise (his answer 2026-10-18 was "always", asked before this finding); `update_drawing` and
`delete_drawings` keep refusing the class; the read-back says it is read-only and may drive ARRSYNC's stop.
