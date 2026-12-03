import { golden } from "./golden.js";

/** An error the fake turns into an envelope (kept local, like DrawingError). */
export class ControlError extends Error {
  constructor(
    public status: number,
    public code: string,
    message: string,
    public details?: unknown,
  ) {
    super(message);
  }
}

type Obj = Record<string, any>;
const bad = (message: string) => new ControlError(400, "INVALID_ARGUMENT", message, { field: "value" });

/** Same rules as core ParameterCoercion (shared/vectors/control/coercion.json). Exported for the vector test. */
export function coerce(p: Obj, v: unknown): unknown {
  if (!p.editable || p.type === "other") throw bad(`'${p.name}' cannot be changed through the bridge.`);
  if (v === null || v === undefined) throw bad(`'${p.name}' needs a value.`);
  const range = (x: number) => {
    if ((p.min !== null && p.min !== undefined && x < p.min) || (p.max !== null && p.max !== undefined && x > p.max))
      throw bad(`'${p.name}' is out of range.`);
  };
  switch (p.type) {
    case "int":
      if (typeof v !== "number" || !Number.isInteger(v)) throw bad(`'${p.name}' is a whole number.`);
      range(v);
      return v;
    case "double":
      if (typeof v !== "number" || !Number.isFinite(v)) throw bad(`'${p.name}' is a number.`);
      range(v);
      return v;
    case "bool":
      if (typeof v !== "boolean") throw bad(`'${p.name}' is true or false.`);
      return v;
    case "string":
      if (typeof v !== "string") throw bad(`'${p.name}' is text.`);
      if (v.length > 200) throw bad(`'${p.name}' must be at most 200 characters.`);
      return v;
    case "enum": {
      const hit = typeof v === "string" ? (p.options as string[]).find((o) => o.toLowerCase() === v.trim().toLowerCase()) : undefined;
      if (!hit) throw bad(`'${p.name}' must be one of: ${(p.options as string[]).join(", ")}.`);
      return hit;
    }
    default:
      throw bad(`'${p.name}' has an unknown type.`);
  }
}

/** Per-chart indicator state and period, seeded from the chart golden; the control routes change it. */
export class FakeControl {
  private indicators = new Map<string, Obj[]>();
  private periods = new Map<string, { type: string; value: number }>();
  readonly templates = ["Default", "LF 1m"];

  /** `seed` gives a chart's indicators before any change (a world's, WP-B1); the default is the chart golden. */
  constructor(private readonly seed: (chartId: string) => Obj[] = () => golden("chart").indicators) {}

  indicatorsOf(chartId: string): Obj[] {
    if (!this.indicators.has(chartId)) this.indicators.set(chartId, this.seed(chartId));
    return this.indicators.get(chartId)!;
  }

  periodOf(chartId: string, fallback: { type: string; value: number }): { type: string; value: number } {
    return this.periods.get(chartId) ?? fallback;
  }

  private find(chartId: string, indicatorId: string, expectName: unknown): Obj {
    const ind = this.indicatorsOf(chartId).find((i) => i.indicatorId === indicatorId);
    if (!ind) throw new ControlError(404, "INDICATOR_NOT_FOUND", `No indicator ${indicatorId} on ${chartId}. Call get_chart.`, { indicatorId });
    if (typeof expectName !== "string") throw new ControlError(400, "INVALID_ARGUMENT", "expectName is required.", { field: "expectName" });
    if (ind.name !== expectName)
      throw new ControlError(409, "INDICATOR_CHANGED", `${indicatorId} is now ${ind.name}, not ${expectName}. Call get_chart again.`, { indicatorId, name: ind.name });
    return ind;
  }

  setParameter(chartId: string, indicatorId: string, body: unknown): Obj {
    const b = (body ?? {}) as Obj;
    for (const k of Object.keys(b))
      if (!["expectName", "parameter", "value"].includes(k)) throw new ControlError(400, "INVALID_ARGUMENT", `Unknown field '${k}'.`, { field: k });
    const ind = this.find(chartId, indicatorId, b.expectName);
    const p = (ind.parameters as Obj[]).find((x) => x.name === b.parameter);
    if (!p) throw new ControlError(400, "INVALID_ARGUMENT", `${ind.name} has no parameter '${b.parameter}'.`, { field: "parameter" });
    p.value = coerce(p, b.value);
    if (ind.name === "EMA" && p.name === "Period") ind.displayName = `EMA(${p.value})`;
    return ind;
  }

  setVisible(chartId: string, indicatorId: string, body: unknown): Obj {
    const b = (body ?? {}) as Obj;
    for (const k of Object.keys(b))
      if (!["expectName", "visible"].includes(k)) throw new ControlError(400, "INVALID_ARGUMENT", `Unknown field '${k}'.`, { field: k });
    const ind = this.find(chartId, indicatorId, b.expectName);
    if (typeof b.visible !== "boolean") throw new ControlError(400, "INVALID_ARGUMENT", "visible is true or false.", { field: "visible" });
    ind.visible = b.visible;
    return ind;
  }

  setPeriod(chartId: string, body: unknown): { type: string; value: number } {
    const b = (body ?? {}) as Obj;
    const p = b.period;
    const types = ["Tick", "Volume", "Range", "Second", "Minute", "Day", "Week"];
    if (!p || typeof p !== "object" || !types.includes(p.type) || !Number.isInteger(p.value) || p.value < 1)
      throw new ControlError(400, "INVALID_ARGUMENT", "period must be { type: Tick|Volume|Range|Second|Minute|Day|Week, value ≥ 1 }.", { field: "period" });
    this.periods.set(chartId, { type: p.type, value: p.value });
    return { type: p.type, value: p.value };
  }

  applyTemplate(body: unknown): void {
    const b = (body ?? {}) as Obj;
    if (typeof b.name !== "string" || !this.templates.includes(b.name))
      throw new ControlError(404, "TEMPLATE_NOT_FOUND", `No chart template '${b.name}'.`, { name: b.name });
  }
}
