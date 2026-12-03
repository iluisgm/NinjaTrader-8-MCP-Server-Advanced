import type { Display } from "./drawings.js";
import { effectiveVisible } from "./drawings.js";

/**
 * D-070 item 5, mirroring core DrawingUsage: a hidden drawing still drives the plans and alerts that use it, so every
 * read of such a plan or alert says so. The fake reads the wire JSON, like core.
 */
export interface DrawingRef {
  drawing: string;
  path: string;
}

/** Bridge output inside a plan or alert: never walked, so a tag in a last check is not taken for a level. */
const SKIP = new Set(["lastCheck", "result", "hostChart", "timing", "actions", "history", "chart", "checks", "issues"]);

export function refsIn(v: unknown, path = ""): DrawingRef[] {
  if (Array.isArray(v)) return v.flatMap((x, i) => refsIn(x, `${path}[${i}]`));
  if (typeof v !== "object" || v === null) return [];
  const o = v as Record<string, unknown>;
  const out: DrawingRef[] = [];
  if (typeof o.drawing === "string" && o.drawing.length > 0 && ("edge" in o || "fibLevel" in o))
    out.push({ drawing: o.drawing, path: (path ? `${path}.` : "") + "drawing" });
  for (const [k, x] of Object.entries(o)) if (!SKIP.has(k)) out.push(...refsIn(x, path ? `${path}.${k}` : k));
  return out;
}

type Period = { type: string; value: number } | null | undefined;
const keyOf = (instrument: unknown, p: Period): string | null =>
  typeof instrument === "string" && p ? `${instrument}|${p.value} ${p.type}` : null;

/** The chart a plan reads its levels from (its recorded host chart), or null. */
export function planChartKey(wire: Record<string, any>): string | null {
  const h = wire.hostChart;
  return h ? keyOf(h.instrument, h.period) : null;
}

/** The chart an alert reads its levels from: a condition alert's chart, or a price alert's period, on its instrument. */
export function alertChartKey(wire: Record<string, any>): string | null {
  return keyOf(wire.instrument, wire.kind === "condition" ? wire.chart?.period : wire.period);
}

export type DisplayOf = (tag: string) => Display | undefined;

export function hiddenRefs(refs: DrawingRef[], chartKey: string | null, displayOf: DisplayOf): DrawingRef[] {
  return refs.filter((r) => {
    const d = displayOf(r.drawing);
    return d !== undefined && !effectiveVisible(d, chartKey);
  });
}

/** Adds levelHidden and hiddenLevels only when a level is hidden (a read with nothing hidden keeps its shape). */
export function annotate<T extends Record<string, any>>(wire: T, chartKey: string | null, displayOf: DisplayOf): T {
  const hidden = hiddenRefs(refsIn(wire), chartKey, displayOf);
  if (hidden.length === 0) return wire;
  return { ...wire, levelHidden: true, hiddenLevels: hidden };
}

/** For set_drawing_display: open plans / active alerts that use any of `tags`, with whether one is hidden on their chart. */
export function affected(
  items: Array<{ id: string; idKey: "planId" | "alertId"; state: string; wire: Record<string, any>; chartKey: string | null }>,
  tags: Set<string>,
  displayOf: DisplayOf,
): Array<Record<string, unknown>> {
  const out: Array<Record<string, unknown>> = [];
  for (const it of [...items].sort((a, b) => (a.id < b.id ? -1 : 1))) {
    const used = refsIn(it.wire).filter((r) => tags.has(r.drawing));
    if (used.length === 0) continue;
    out.push({
      [it.idKey]: it.id,
      state: it.state,
      drawings: [...new Set(used.map((u) => u.drawing))],
      levelHidden: hiddenRefs(used, it.chartKey, displayOf).length > 0,
    });
  }
  return out;
}
