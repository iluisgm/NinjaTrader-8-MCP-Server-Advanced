# addon/Probes

Throwaway files for PC probes. **Never installed by `scripts/install-addon.ps1`.**

- `AgentBridgePnlProbe.cs` — T-122 part 2 (read-only, one Sim account): account P&L values, `AccountItemUpdate` rate,
  auto-liquidation settings. Copy into `bin\Custom\AddOns\AgentBridge\` for the run, delete it after (design/SESSIONS.md).
- `AgentBridgeCompilerProbe.cs` — T-004 copies it into `Documents\NinjaTrader 8\bin\Custom\AddOns\` with NinjaTrader
  **closed**, compiles once in the NinjaScript Editor, records the result in `design/PROBES.md` §P1, then deletes it
  again (NinjaTrader closed) and recompiles. It has no NinjaTrader types.
- `AgentBridgeDrawingProbe.cs` - P15 (DC-0, D-070): reflection dump of the drawing tools, z-order matrix, price marker, stroke
  opacity. **Unchecked text, never compiled.** Draws and removes only `PROBE15_*` objects on one chart through its helper;
  no orders, no settings. Driven by `probe-p15.go` in the bridge folder (`<command> <chartId>`: dump, z, marker, opacity,
  cleanup). Procedure and result tables: `design/PROBES.md` section P15. Copy it in for the run, delete it after.
- `AgentBridgeDragProbe.cs` - P16 (2026-10-18): can a rectangle the bridge draws be dragged with the mouse? Six variants (default,
  `IsLocked=false`, `+DrawingState=Normal`, `+IsSelected`, an owner-less Rectangle put on the chart panel, a control). Type-checks against
  NinjaTrader's DLLs (0 errors, run with the probe added to `scripts/typecheck-addon.ps1`'s compile list); **never run yet**. Draws and removes
  only `PROBE16_*` objects; no orders, no settings. Driven by `probe-p16.go` (`<command> <chartId>`: dump, drag, report, cleanup).
  Procedure: `design/PROBES.md` section P16. Copy it in for the run, delete it after.
