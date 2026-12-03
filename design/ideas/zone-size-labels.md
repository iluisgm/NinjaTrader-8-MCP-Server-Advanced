# Zone size labels: points and $ risk printed on every zone

**Status:** idea, 2026-11-20. Asked for by the owner. Nothing built, nothing compiled.
**Labels:** *verified-source* = read in this repo's code. *observed* = seen on the owner's charts on 2026-11-20.

---

## 1. What the owner wants

Right above every support/resistance zone, a small text with the zone's height and what a stop across it costs:

```
35 pts · $70 / MNQ
```

Read from the zone itself (top - bottom), never typed by hand, and always visible next to the price axis.

## 2. Why it needs code

| Fact | Label |
|---|---|
| A zone's `label` ("D S", "5m R") is stored but not painted on the chart | observed (screenshots 11-20) |
| Full-width zones are painted by the bridge as `RegionHighlightY`; dated zones as `Rectangle` | verified-source (`drawing-controls.md` §2) |
| The workaround today is one `draw_tool text` per zone. A text is pinned to a bar **time**, so it scrolls left as bars print and has to be re-anchored by hand | observed (11-20, tags `AB_D_0021`..`AB_D_0031`) |
| The workaround text is a separate drawing: moving or deleting the zone leaves the text behind with stale numbers | inferred |

## 3. Proposal

- **AddOn (paint):** when a zone has `showSize` on, paint one text line just above its top edge, **pinned to the right
  edge of the price panel** (screen-x, not a bar time), in the zone's colour at full opacity. Recomputed on every paint
  from the zone's own top/bottom, so a move or resize updates it and a delete removes it.
- **Text:** `{pts} pts · ${pts × pointValue} / {symbol}`. Point value from the instrument (`MasterInstrument.PointValue`,
  MNQ = 2). Optional `× qty` term when a size is given.
- **MCP / core:** `draw_zone` and `update_drawing` take `showSize: boolean` (default off? owner call) and optional
  `sizeQty`. Store field in `drawings.json` (schema bump; `EnsureOnly` lists must learn the field, see
  `drawing-controls.md` §2).
- **Also paint `label`** on the same line when present (`5m S · 35 pts · $70`), which fixes the invisible-label gap.
- Start custom painting with `if (IsInHitTest) return;` so the text is not clickable (NT8 hit-test trap).

## 4. Owner's answers (2026-11-24)

Asked again on 11-24: "if we need to do code to get this done, let's do that". The time-pinned text workaround
(`AB_D_0042`..`0049`) had scrolled off his 30 s chart within minutes, and he read that as "you removed them".

1. **Default ON** for every zone. He runs a support/resistance scan every trading day and wants the cost on all of them.
2. **`$ / 1 MNQ`** (format he accepted: `$70.00 · 35 pts`). Size multiplier not asked for.
3. **Always visible.** The point of the request is that it never scrolls away, so pin it to the right edge (screen-x), per §3.
4. Zones are drawn with `scope: "instrument"`, so the label must paint on every chart the zone appears on.

## 5. Done looks like

On a live chart: a zone drawn by `draw_zone` shows its size text at the right edge; `update_drawing moveTicks` or a
top/bottom change updates the text; `delete_drawings` removes both; the text never scrolls with the bars.
