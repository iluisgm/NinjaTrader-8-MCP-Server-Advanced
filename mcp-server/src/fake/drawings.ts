import { randomBytes } from "node:crypto";
import { golden } from "./golden.js";

/** An error the fake turns into an envelope (same shape as FakeHttpError, kept local to avoid an import cycle). */
export class DrawingError extends Error {
  constructor(
    public status: number,
    public code: string,
    message: string,
    public details?: unknown,
  ) {
    super(message);
  }
}

const bad = (field: string, message: string) => new DrawingError(400, "INVALID_ARGUMENT", message, { field });
const HEX = /^#[0-9A-Fa-f]{6}$/;
const TIME = /^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}(:\d{2}(\.\d{1,3})?)?(Z|[+-]\d{2}:\d{2})$/;
export const MAX_PER_INSTRUMENT = 500;
export const MAX_PER_DELETE = 200;
export const CONFIRM_TTL_MS = 120_000;

type Obj = Record<string, any>;

function isObj(v: unknown): v is Obj {
  return typeof v === "object" && v !== null && !Array.isArray(v);
}

function only(o: Obj, keys: string[], prefix = ""): void {
  for (const k of Object.keys(o)) if (!keys.includes(k)) throw bad(prefix + k, `Unknown field '${prefix + k}'.`);
}

function price(o: Obj, k: string): number | null {
  if (o[k] === undefined || o[k] === null) return null;
  if (typeof o[k] !== "number" || !(o[k] > 0)) throw bad(k, `'${k}' must be a price above 0.`);
  return o[k];
}

function time(o: Obj, k: string, prefix = ""): string | null {
  if (o[k] === undefined || o[k] === null) return null;
  if (typeof o[k] !== "string" || !TIME.test(o[k]) || Number.isNaN(Date.parse(o[k])))
    throw bad(prefix + k, `'${prefix + k}' must be an ISO-8601 time with an offset.`);
  return o[k];
}

function label(o: Obj): string | null {
  if (o.label === undefined || o.label === null) return null;
  if (typeof o.label !== "string") throw bad("label", "'label' must be a string.");
  if (o.label.length > 60) throw bad("label", "'label' must be at most 60 characters.");
  return o.label.length ? o.label : null;
}

function int(o: Obj, k: string, min: number, max: number, field: string): number {
  if (typeof o[k] !== "number" || !Number.isInteger(o[k]) || o[k] < min || o[k] > max)
    throw bad(field, `'${field}' must be a whole number from ${min} to ${max}.`);
  return o[k];
}

function color(o: Obj, k: string, field: string): string {
  if (typeof o[k] !== "string" || !HEX.test(o[k]))
    throw bad(field, `'${field}' must be a 6-digit colour like #808080; set transparency with ${k === "outline" ? "style.outlineOpacity" : "style.opacity"}.`);
  return o[k].toUpperCase();
}

function dash(o: Obj, field: string): string {
  if (!["solid", "dash", "dot"].includes(o.dash)) throw bad(field, `'${field}' must be solid, dash or dot.`);
  return o.dash;
}

/** Style with defaults (API.md §5.5); applies the fields present in `s`. */
export function applyStyle(base: Obj, s: unknown): Obj {
  const out = { ...base };
  if (s === undefined || s === null) return out;
  if (!isObj(s)) throw bad("style", "'style' must be an object.");
  only(s, ["color", "opacity", "outline", "outlineOpacity", "width", "dash"], "style.");
  if (s.color !== undefined) out.color = color(s, "color", "style.color");
  if (s.outline !== undefined) out.outline = s.outline === null ? null : color(s, "outline", "style.outline");
  if (s.opacity !== undefined) out.opacity = int(s, "opacity", 0, 100, "style.opacity");
  if (s.outlineOpacity !== undefined) out.outlineOpacity = int(s, "outlineOpacity", 0, 100, "style.outlineOpacity");
  if (s.width !== undefined) out.width = int(s, "width", 1, 5, "style.width");
  if (s.dash !== undefined) out.dash = dash(s, "style.dash");
  return out;
}

const DEFAULT_STYLE = { color: "#808080", opacity: 20, outline: null as string | null, outlineOpacity: 100, width: 1, dash: "solid" };

/** The kinds that have a border (core DrawingStyle.OutlineKinds). */
const OUTLINE_KINDS = ["zone", "rectangle", "ellipse", "triangle", "regionX"];

function checkOutlineOpacityFor(kind: string, style: unknown): void {
  if (isObj(style) && style.outlineOpacity !== undefined && !OUTLINE_KINDS.includes(kind))
    throw bad("style.outlineOpacity", `A ${kind} has no border; 'style.outlineOpacity' is for zone, rectangle, ellipse, triangle and regionX.`);
}

function wireStyle(s: Obj): Obj {
  return { color: s.color, opacity: s.opacity, outline: s.outline ?? s.color, outlineOpacity: s.outlineOpacity ?? 100, width: s.width, dash: s.dash };
}

// ---- display (D-070): visible, price marker, layer, per-chart overrides keyed "instrument|period" ----

export interface DisplayOverride {
  visible?: boolean;
  priceMarker?: boolean;
  layer?: string;
}
export interface Display {
  visible: boolean;
  priceMarker: boolean;
  layer: string;
  /** The drawing's own lock (not per chart): true = the mouse cannot move it. Owner, 2026-10-18: locked by default. */
  locked: boolean;
  overrides: Record<string, DisplayOverride>;
}
/** What a chart shows: its override where there is one, else the drawing's own value (core Display.Effective). */
export function effectiveVisible(d: Display, chartKey: string | null): boolean {
  const o = chartKey !== null ? d.overrides[chartKey] : undefined;
  return o?.visible !== undefined ? o.visible : d.visible;
}

const LAYERS = ["behindBars", "default"];
// Owner, 2026-10-18: every agent drawing goes behind the candles and is locked, unless he says otherwise.
const defaultDisplay = (): Display => ({ visible: true, priceMarker: true, layer: "behindBars", locked: true, overrides: {} });
const cloneDisplay = (d: Display): Display => ({ ...d, overrides: Object.fromEntries(Object.entries(d.overrides).map(([k, v]) => [k, { ...v }])) });
const signature = (d: Display): string => JSON.stringify([d.visible, d.priceMarker, d.layer, d.locked, Object.entries(d.overrides).sort(([a], [b]) => (a < b ? -1 : 1))]);

function wireDisplay(d: Display): Obj {
  const overrides: Obj = {};
  for (const [k, v] of Object.entries(d.overrides).sort(([a], [b]) => (a < b ? -1 : 1))) overrides[k] = { ...v };
  return { visible: d.visible, priceMarker: d.priceMarker, layer: d.layer, locked: d.locked, overrides };
}

interface Tri {
  set: boolean;
  inherit: boolean;
  value: boolean | string;
}

function tri(body: Obj, key: string): Tri {
  const v = body[key];
  if (v === undefined || v === null) return { set: false, inherit: false, value: false };
  if (typeof v === "boolean") return { set: true, inherit: false, value: v };
  if (v === "inherit") return { set: true, inherit: true, value: false };
  throw bad(key, `'${key}' must be true, false or "inherit".`);
}

function layerOf(body: Obj): Tri {
  const v = body.layer;
  if (v === undefined || v === null) return { set: false, inherit: false, value: "default" };
  if (v === "inherit") return { set: true, inherit: true, value: "default" };
  if (typeof v === "string" && LAYERS.includes(v)) return { set: true, inherit: false, value: v };
  throw bad("layer", `'layer' must be behindBars, default or "inherit".`);
}

/** The kind rules shared by create and patch (same as core DrawingSpec.Validate). */
function validateKind(kind: string, top: number | null, bottom: number | null, p: number | null, from: string | null, to: string | null): void {
  if (kind === "zone") {
    if (p !== null) throw bad("price", "A zone has top and bottom, not price.");
    if (top === null) throw bad("top", "A zone needs top.");
    if (bottom === null) throw bad("bottom", "A zone needs bottom.");
    if (top <= bottom) throw bad("top", "top must be above bottom.");
    if (from !== null && to !== null && Date.parse(from) >= Date.parse(to)) throw bad("to", "to must be after from.");
    return;
  }
  if (top !== null) throw bad("top", "A line has price, not top.");
  if (bottom !== null) throw bad("bottom", "A line has price, not bottom.");
  if (p === null) throw bad("price", "A line needs price.");
  if (to !== null) throw bad("to", "A line has no 'to': it extends to the right edge.");
  if (kind === "hray" && from === null) throw bad("from", "An hray needs from (where the ray starts).");
  if (kind === "hline" && from !== null) throw bad("from", "An hline spans the whole chart; use hray to start at a time.");
}

/** D-034 tool kinds: anchor count, time-only, shape (opacity = fill). Same table as core ToolKinds. */
export const TOOL_RULES: Record<string, { anchors: number; timeOnly?: boolean }> = {
  line: { anchors: 2 }, ray: { anchors: 2 }, extendedLine: { anchors: 2 }, arrowLine: { anchors: 2 },
  vline: { anchors: 1, timeOnly: true }, rectangle: { anchors: 2 }, ellipse: { anchors: 2 }, triangle: { anchors: 3 },
  regionX: { anchors: 2, timeOnly: true }, text: { anchors: 1 }, marker: { anchors: 1 },
  fibRetracement: { anchors: 2 }, fibExtension: { anchors: 3 }, riskReward: { anchors: 2 },
};
export const MARKERS = ["arrowUp", "arrowDown", "dot", "diamond", "square", "triangleUp", "triangleDown"];

function parseAnchors(body: Obj, kind: string): Array<{ time: string; price: number | null }> {
  const rule = TOOL_RULES[kind];
  if (!Array.isArray(body.anchors)) throw bad("anchors", `A ${kind} needs 'anchors'.`);
  if (body.anchors.length !== rule.anchors) throw bad("anchors", `A ${kind} needs exactly ${rule.anchors} anchor(s).`);
  return body.anchors.map((a: unknown) => {
    if (!isObj(a)) throw bad("anchors", "Each anchor must be an object { time, price }.");
    only(a, ["time", "price"], "anchors.");
    const t = time(a, "time", "anchors.");
    if (t === null) throw bad("anchors.time", "Each anchor needs a time.");
    const p = a.price === undefined || a.price === null ? null : a.price;
    if (p !== null && (typeof p !== "number" || !(p > 0))) throw bad("anchors.price", "anchor price must be above 0.");
    if (rule.timeOnly && p !== null) throw bad("anchors.price", `A ${kind} is placed by time only.`);
    if (!rule.timeOnly && p === null) throw bad("anchors.price", `Each anchor of a ${kind} needs a price.`);
    return { time: t, price: p };
  });
}

function parseExtras(body: Obj, kind: string): { text: string | null; marker: string | null; ratio: number | null } {
  let text: string | null = null, marker: string | null = null, ratio: number | null = null;
  if (kind === "text") {
    if (typeof body.text !== "string" || body.text.trim() === "") throw bad("text", "A text drawing needs 'text'.");
    if (body.text.length > 200) throw bad("text", "'text' must be at most 200 characters.");
    text = body.text;
  } else if (body.text !== undefined) throw bad("text", "'text' is only for kind text.");
  if (kind === "marker") {
    if (!MARKERS.includes(body.marker)) throw bad("marker", `marker must be one of ${MARKERS.join(", ")}.`);
    marker = body.marker;
  } else if (body.marker !== undefined) throw bad("marker", "'marker' is only for kind marker.");
  if (kind === "riskReward") {
    if (typeof body.ratio !== "number" || !(body.ratio > 0) || body.ratio > 20) throw bad("ratio", "A riskReward needs 'ratio' in (0, 20].");
    ratio = body.ratio;
  } else if (body.ratio !== undefined) throw bad("ratio", "'ratio' is only for kind riskReward.");
  return { text, marker, ratio };
}

function validateTool(kind: string, a: Array<{ time: string; price: number | null }>): void {
  if (kind === "riskReward" && a[0].price === a[1].price) throw bad("anchors", "A riskReward's entry and stop must differ.");
  if ((kind === "rectangle" || kind === "ellipse") && a[0].price === a[1].price) throw bad("anchors", `A ${kind}'s corners must be at different prices.`);
  if (kind === "regionX" && Date.parse(a[0].time) === Date.parse(a[1].time)) throw bad("anchors", "A regionX needs two different times.");
  if (["line", "ray", "extendedLine", "arrowLine", "fibRetracement"].includes(kind) && Date.parse(a[0].time) === Date.parse(a[1].time) && a[0].price === a[1].price)
    throw bad("anchors", `The two anchors of a ${kind} must differ.`);
}

function parseTool(body: Obj): Obj {
  only(body, ["chartId", "kind", "anchors", "text", "marker", "ratio", "scope", "label", "style"]);
  if (typeof body.chartId !== "string" || body.chartId.trim() === "") throw bad("chartId", "'chartId' is required.");
  const scope = body.scope ?? "chart";
  if (!["chart", "instrument"].includes(scope)) throw bad("scope", "scope must be chart or instrument.");
  const anchors = parseAnchors(body, body.kind);
  const extras = parseExtras(body, body.kind);
  checkOutlineOpacityFor(body.kind, body.style);
  const spec = { chartId: body.chartId, kind: body.kind, scope, anchors, ...extras, label: label(body), style: applyStyle(DEFAULT_STYLE, body.style) };
  validateTool(spec.kind, spec.anchors);
  return spec;
}

/** Validates a POST /v1/drawings body; returns the normalised spec. Exported for the shared create vectors. */
export function parseSpec(body: unknown): Obj {
  if (!isObj(body)) throw bad("body", "The body must be a JSON object.");
  if (typeof body.kind === "string" && TOOL_RULES[body.kind]) return parseTool(body);
  only(body, ["chartId", "kind", "scope", "top", "bottom", "price", "from", "to", "label", "style"]);
  for (const k of ["chartId", "kind"])
    if (typeof body[k] !== "string" || body[k].trim() === "") throw bad(k, `'${k}' is required.`);
  if (!["zone", "hline", "hray"].includes(body.kind)) throw bad("kind", "kind must be zone, hline or hray.");
  const scope = body.scope ?? "chart";
  if (!["chart", "instrument"].includes(scope)) throw bad("scope", "scope must be chart or instrument.");
  checkOutlineOpacityFor(body.kind, body.style);
  const spec = {
    chartId: body.chartId,
    kind: body.kind,
    scope,
    top: price(body, "top"),
    bottom: price(body, "bottom"),
    price: price(body, "price"),
    from: time(body, "from"),
    to: time(body, "to"),
    label: label(body),
    style: applyStyle(DEFAULT_STYLE, body.style),
  };
  validateKind(spec.kind, spec.top, spec.bottom, spec.price, spec.from, spec.to);
  return spec;
}

const round = (v: number | null, tick = 0.25) => (v === null ? null : Math.round(Math.round(v / tick) * tick * 1e10) / 1e10);

interface AgentDrawing {
  anchors?: Array<{ time: string; price: number | null }>;
  text?: string | null;
  marker?: string | null;
  ratio?: number | null;
  tag: string;
  kind: string;
  scope: string;
  instrument: string;
  periodText: string;
  top: number | null;
  bottom: number | null;
  price: number | null;
  from: string | null;
  to: string | null;
  label: string | null;
  style: Obj;
  display: Display;
  createdAt: string;
  updatedAt: string;
}

export interface ChartRef {
  chartId: string;
  instrument: string;
  periodText: string;
}

/**
 * The fake bridge's drawings (API.md §5.5): the same rules as core DrawingStore. Seeded from the drawings golden, so
 * chart c1 has two agent drawings, one hand drawing (user) and one indicator drawing.
 */
export class FakeDrawings {
  private agent: AgentDrawing[] = [];
  private foreign: Obj[] = [];
  private nextZone = 1;
  private nextLine = 1;
  private nextDraw = 1;
  private pending = new Map<string, { hash: string; expires: number }>();
  now = () => Date.now();

  constructor(private readonly chartRef: (chartId: string) => ChartRef) {
    this.seed();
  }

  /** Back to the golden state (the fake restores a deleted hand drawing this way). */
  seed(): void {
    const g = golden("drawings").drawings as Obj[];
    this.agent = g
      .filter((d) => d.owner === "agent")
      .map((d) => ({
        tag: d.tag, kind: d.kind, scope: d.scope, instrument: d.instrument, periodText: this.chartRef(d.chartId).periodText,
        top: d.top ?? null, bottom: d.bottom ?? null, price: d.price ?? null, from: d.from, to: d.to, label: d.label,
        style: { ...d.style }, display: d.display ? cloneDisplay(d.display) : defaultDisplay(), createdAt: d.createdAt, updatedAt: d.updatedAt,
      }));
    this.foreign = g.filter((d) => d.owner !== "agent").map((d) => ({ ...d, styleFields: d.owner === "user" ? ["color", "width", "dash", "opacity"] : [] }));
    this.nextZone = 1 + this.agent.filter((d) => d.kind === "zone").length;
    this.nextLine = 1 + this.agent.filter((d) => d.kind !== "zone").length;
  }

  /** The display of an agent drawing, or undefined (a hand drawing, an indicator's, an unknown tag). */
  displayOf(tag: string): Display | undefined {
    return this.agent.find((d) => d.tag === tag)?.display;
  }

  private shows(d: AgentDrawing, c: ChartRef): boolean {
    return d.instrument === c.instrument && (d.scope === "instrument" || d.periodText === c.periodText);
  }

  private wire(d: AgentDrawing, chartId: string): Obj {
    const o: Obj = { tag: d.tag, kind: d.kind, owner: "agent", chartId, instrument: d.instrument, scope: d.scope };
    if (TOOL_RULES[d.kind]) {
      o.anchors = (d.anchors ?? []).map((a) => (TOOL_RULES[d.kind].timeOnly ? { time: a.time } : { time: a.time, price: a.price }));
      if (d.text) o.text = d.text;
      if (d.marker) o.marker = d.marker;
      if (d.ratio !== null && d.ratio !== undefined) o.ratio = d.ratio;
      return { ...o, label: d.label, style: wireStyle(d.style), display: wireDisplay(d.display), createdAt: d.createdAt, updatedAt: d.updatedAt };
    }
    if (d.kind === "zone") Object.assign(o, { top: d.top, bottom: d.bottom });
    else o.price = d.price;
    return { ...o, from: d.from, to: d.to, label: d.label, style: wireStyle(d.style), display: wireDisplay(d.display), createdAt: d.createdAt, updatedAt: d.updatedAt };
  }

  private foreignWire(f: Obj): Obj {
    const { styleFields: _s, ...rest } = f;
    return rest;
  }

  list(chartId: string, owner: string): Obj {
    const c = this.chartRef(chartId);
    const out: Obj[] = [];
    if (owner === "all" || owner === "agent")
      out.push(...this.agent.filter((d) => this.shows(d, c)).sort((a, b) => (a.tag < b.tag ? -1 : 1)).map((d) => this.wire(d, chartId)));
    out.push(...this.foreign.filter((f) => f.chartId === chartId && (owner === "all" || owner === f.owner)).map((f) => this.foreignWire(f)));
    return { drawings: out };
  }

  create(body: unknown): Obj {
    const s = parseSpec(body);
    const c = this.chartRef(s.chartId);
    if (this.agent.filter((d) => d.instrument === c.instrument).length >= MAX_PER_INSTRUMENT)
      throw new DrawingError(422, "LIMIT_EXCEEDED", `At most ${MAX_PER_INSTRUMENT} agent drawings per instrument.`, { max: MAX_PER_INSTRUMENT });
    const now = new Date(this.now()).toISOString();
    if (TOOL_RULES[s.kind]) {
      const t: AgentDrawing = {
        tag: `AB_D_${String(this.nextDraw++).padStart(4, "0")}`, kind: s.kind, scope: s.scope, instrument: c.instrument, periodText: c.periodText,
        top: null, bottom: null, price: null, from: null, to: null, label: s.label, style: s.style, display: defaultDisplay(), createdAt: now, updatedAt: now,
        anchors: s.anchors.map((a: Obj) => ({ time: a.time, price: a.price === null ? null : round(a.price) })), text: s.text, marker: s.marker, ratio: s.ratio,
      };
      this.agent.push(t);
      return this.wire(t, s.chartId);
    }
    const tag = s.kind === "zone" ? `AB_Z_${String(this.nextZone++).padStart(4, "0")}` : `AB_L_${String(this.nextLine++).padStart(4, "0")}`;
    const d: AgentDrawing = {
      tag, kind: s.kind, scope: s.scope, instrument: c.instrument, periodText: c.periodText,
      top: round(s.top), bottom: round(s.bottom), price: round(s.price), from: s.from, to: s.to, label: s.label, style: s.style,
      display: defaultDisplay(), createdAt: now, updatedAt: now,
    };
    this.agent.push(d);
    return this.wire(d, s.chartId);
  }

  patch(tag: string, body: unknown): Obj {
    if (!isObj(body)) throw bad("body", "The body must be a JSON object.");
    if (Object.keys(body).length === 0) throw bad("body", "Nothing to change.");
    const i = this.agent.findIndex((d) => d.tag === tag);
    if (i < 0) {
      const f = this.foreign.find((x) => x.tag === tag);
      if (!f) throw new DrawingError(404, "DRAWING_NOT_FOUND", `No drawing with tag '${tag}'.`, { tag });
      if (f.owner !== "user") throw new DrawingError(403, "INDICATOR_DRAWING", `'${tag}' belongs to an indicator and can never be changed.`, { tag });
      return this.patchUser(f, body);
    }
    if (TOOL_RULES[this.agent[i].kind]) return this.patchTool(i, body);
    only(body, ["top", "bottom", "price", "from", "to", "label", "style", "moveTicks", "anchors"]);
    if (body.anchors !== undefined) throw bad("anchors", "anchors is for the trader's hand drawings.");
    const d = { ...this.agent[i], style: { ...this.agent[i].style }, display: cloneDisplay(this.agent[i].display) };
    if (body.moveTicks !== undefined && body.moveTicks !== null) {
      for (const k of ["top", "bottom", "price"]) if (body[k] !== undefined) throw bad("moveTicks", `moveTicks cannot be combined with ${k}.`);
      if (!Number.isInteger(body.moveTicks)) throw bad("moveTicks", "'moveTicks' must be a whole number.");
      const shift = body.moveTicks * 0.25;
      if (d.top !== null) d.top = round(d.top + shift);
      if (d.bottom !== null) d.bottom = round(d.bottom + shift);
      if (d.price !== null) d.price = round(d.price + shift);
    }
    for (const k of ["top", "bottom", "price"] as const)
      if (body[k] !== undefined) {
        const v = price(body, k);
        if (v === null) throw bad(k, `'${k}' cannot be null.`);
        d[k] = round(v);
      }
    if (body.from !== undefined) d.from = time(body, "from");
    if (body.to !== undefined) d.to = time(body, "to");
    if (body.label !== undefined) d.label = label(body);
    if (body.style !== undefined) {
      checkOutlineOpacityFor(d.kind, body.style);
      d.style = applyStyle(d.style, body.style);
    }
    validateKind(d.kind, d.top, d.bottom, d.price, d.from, d.to);
    d.updatedAt = new Date(this.now()).toISOString();
    this.agent[i] = d;
    return this.wire(d, this.chartIdFor(d));
  }

  private patchTool(i: number, body: Obj): Obj {
    only(body, ["moveTicks", "anchors", "text", "marker", "ratio", "label", "style", "top", "bottom", "price", "from", "to"]);
    const d: AgentDrawing = {
      ...this.agent[i],
      style: { ...this.agent[i].style },
      display: cloneDisplay(this.agent[i].display),
      anchors: (this.agent[i].anchors ?? []).map((a) => ({ ...a })),
    };
    for (const k of ["top", "bottom", "price", "from", "to"]) if (body[k] !== undefined) throw bad(k, `A ${d.kind} is placed by anchors, not ${k}.`);
    const rule = TOOL_RULES[d.kind];
    if (body.moveTicks !== undefined && body.moveTicks !== null) {
      if (rule.timeOnly) throw bad("moveTicks", `A ${d.kind} has no price to move.`);
      if (!Number.isInteger(body.moveTicks)) throw bad("moveTicks", "'moveTicks' must be a whole number.");
      for (const a of d.anchors!) a.price = round((a.price ?? 0) + body.moveTicks * 0.25);
    }
    if (body.anchors !== undefined) {
      if (!Array.isArray(body.anchors) || body.anchors.length === 0) throw bad("anchors", "'anchors' must be a non-empty array.");
      for (const a of body.anchors) {
        if (!isObj(a)) throw bad("anchors", "Each anchor change must be an object.");
        only(a, ["index", "price", "time"], "anchors.");
        if (!Number.isInteger(a.index) || a.index < 0 || a.index >= d.anchors!.length) throw bad("anchors.index", "anchors.index is out of range.");
        if (a.price !== undefined) {
          if (rule.timeOnly) throw bad("anchors.price", `A ${d.kind} is placed by time only.`);
          if (body.moveTicks !== undefined) throw bad("moveTicks", "moveTicks cannot be combined with anchor prices.");
          d.anchors![a.index].price = round(price(a, "price"));
        }
        if (a.time !== undefined) d.anchors![a.index].time = time(a, "time", "anchors.")!;
      }
    }
    if (body.text !== undefined) {
      if (d.kind !== "text") throw bad("text", "'text' is only for kind text.");
      if (typeof body.text !== "string" || body.text.trim() === "" || body.text.length > 200) throw bad("text", "text must be 1 to 200 characters.");
      d.text = body.text;
    }
    if (body.marker !== undefined) {
      if (d.kind !== "marker") throw bad("marker", "'marker' is only for kind marker.");
      if (!MARKERS.includes(body.marker)) throw bad("marker", `marker must be one of ${MARKERS.join(", ")}.`);
      d.marker = body.marker;
    }
    if (body.ratio !== undefined) {
      if (d.kind !== "riskReward") throw bad("ratio", "'ratio' is only for kind riskReward.");
      if (typeof body.ratio !== "number" || !(body.ratio > 0) || body.ratio > 20) throw bad("ratio", "ratio must be in (0, 20].");
      d.ratio = body.ratio;
    }
    if (body.label !== undefined) d.label = label(body);
    if (body.style !== undefined) {
      checkOutlineOpacityFor(d.kind, body.style);
      d.style = applyStyle(d.style, body.style);
    }
    validateTool(d.kind, d.anchors!);
    d.updatedAt = new Date(this.now()).toISOString();
    this.agent[i] = d;
    return this.wire(d, this.chartIdFor(d));
  }

  private chartIdFor(d: AgentDrawing): string {
    return golden("charts").charts.find((c: Obj) => this.shows(d, this.chartRef(c.chartId)))?.chartId ?? "c1";
  }

  private patchUser(f: Obj, body: Obj): Obj {
    for (const k of Object.keys(body))
      if (!["moveTicks", "anchors", "style"].includes(k)) throw bad(k, `A hand drawing accepts only moveTicks, anchors and style; not '${k}'.`);
    const moved = { ...f, anchors: f.anchors.map((a: Obj) => ({ ...a })) };
    if (body.moveTicks !== undefined && body.moveTicks !== null) {
      if (!Number.isInteger(body.moveTicks)) throw bad("moveTicks", "'moveTicks' must be a whole number.");
      for (const a of moved.anchors) a.price = round(a.price + body.moveTicks * 0.25);
    }
    if (body.anchors !== undefined) {
      if (!Array.isArray(body.anchors) || body.anchors.length === 0) throw bad("anchors", "'anchors' must be a non-empty array.");
      for (const a of body.anchors) {
        if (!isObj(a)) throw bad("anchors", "Each anchor must be an object.");
        only(a, ["index", "price", "time"], "anchors.");
        if (!Number.isInteger(a.index) || a.index < 0 || a.index >= f.anchors.length) throw bad("anchors.index", "anchors.index is out of range.");
        if (a.price !== undefined && body.moveTicks !== undefined) throw bad("moveTicks", "moveTicks cannot be combined with anchor prices.");
        if (a.price !== undefined) moved.anchors[a.index].price = round(price(a, "price"));
        if (a.time !== undefined) moved.anchors[a.index].time = time(a, "time", "anchors.");
      }
    }
    if (body.style !== undefined) {
      if (!isObj(body.style)) throw bad("style", "'style' must be an object.");
      for (const k of Object.keys(body.style)) {
        if (!["color", "width", "dash", "opacity"].includes(k)) throw bad(`style.${k}`, `A hand drawing's style takes color, width, dash or opacity; not '${k}'.`);
        if (!f.styleFields.includes(k)) throw bad(`style.${k}`, `This drawing has no ${k}.`);
      }
      applyStyle(DEFAULT_STYLE, body.style); // validation only: the fake does not keep hand-drawing styles
    }
    Object.assign(f, moved);
    return this.foreignWire(f);
  }

  /** POST /v1/drawings/display (D-070): the same rules as core DrawingStore.SetDisplay. */
  setDisplay(body: unknown): Obj {
    if (!isObj(body)) throw bad("body", "The body must be a JSON object.");
    only(body, ["tags", "filter", "visible", "priceMarker", "layer", "locked", "onChart", "dryRun"]);
    const hasTags = body.tags !== undefined && body.tags !== null;
    const hasFilter = body.filter !== undefined && body.filter !== null;
    if (hasTags === hasFilter) throw bad("tags", "Give exactly one of tags or filter.");
    const dryRun = body.dryRun === true;
    const visible = tri(body, "visible");
    const marker = tri(body, "priceMarker");
    const layer = layerOf(body);
    const locked = tri(body, "locked");
    if (locked.inherit) throw bad("locked", `'locked' must be true or false (it is not set per chart).`);
    if (!visible.set && !marker.set && !layer.set && !locked.set) throw bad("body", "Nothing to change: give visible, priceMarker, layer or locked.");

    let chart: ChartRef | null = null;
    if (body.onChart !== undefined && body.onChart !== null) {
      if (typeof body.onChart !== "string" || body.onChart === "") throw bad("onChart", "'onChart' must be a chartId.");
      chart = this.chartRef(body.onChart);
    } else if (visible.inherit || marker.inherit || layer.inherit) {
      throw bad("onChart", `"inherit" removes a chart's override; give onChart (a chartId).`);
    }

    let matched: AgentDrawing[] = [];
    if (hasTags) {
      if (!Array.isArray(body.tags) || body.tags.length === 0) throw bad("tags", "'tags' must be a non-empty array of tags.");
      if (body.tags.length > MAX_PER_DELETE) throw new DrawingError(422, "LIMIT_EXCEEDED", `At most ${MAX_PER_DELETE} tags per call.`, { max: MAX_PER_DELETE });
      for (const tag of new Set<string>(body.tags)) {
        if (typeof tag !== "string" || tag === "") throw bad("tags", "Each tag must be a non-empty string.");
        const d = this.agent.find((x) => x.tag === tag);
        if (d) {
          if (chart && !this.shows(d, chart))
            throw bad("onChart", `'${tag}' is not shown on that chart (scope ${d.scope}, ${d.instrument} ${d.periodText}).`);
          matched.push(d);
          continue;
        }
        const f = this.foreign.find((x) => x.tag === tag);
        if (!f) throw new DrawingError(404, "DRAWING_NOT_FOUND", `No drawing with tag '${tag}'.`, { tag });
        if (f.owner !== "user") throw new DrawingError(403, "INDICATOR_DRAWING", `'${tag}' belongs to an indicator and can never be changed.`, { tag });
        throw new DrawingError(501, "UNSUPPORTED", `'${tag}' is the trader's hand drawing; display controls cover the agent's own drawings only.`, { tag });
      }
    } else {
      const f = body.filter;
      if (!isObj(f)) throw bad("filter", "'filter' must be an object.");
      only(f, ["chartId", "instrument", "kind", "owner", "createdAfter", "createdBefore"], "filter.");
      if (f.owner !== undefined && f.owner !== "agent")
        throw bad("filter.owner", "Display controls cover the agent's own drawings only; leave filter.owner out.");
      const after = time(f, "createdAfter", "filter.");
      const before = time(f, "createdBefore", "filter.");
      if (!f.chartId && !f.instrument && !f.kind && !after && !before) throw bad("filter", "The filter needs at least one of chartId, instrument, kind, createdAfter, createdBefore.");
      const fchart = f.chartId ? this.chartRef(f.chartId) : null;
      matched = this.agent.filter((d) =>
        (!fchart || this.shows(d, fchart)) && (!chart || this.shows(d, chart)) && (!f.instrument || d.instrument === f.instrument)
        && (!f.kind || d.kind === f.kind) && (!after || Date.parse(d.createdAt) > Date.parse(after))
        && (!before || Date.parse(d.createdAt) < Date.parse(before)));
    }
    if (matched.length > MAX_PER_DELETE)
      throw new DrawingError(422, "LIMIT_EXCEEDED", `At most ${MAX_PER_DELETE} drawings per call; this matches ${matched.length}.`, { max: MAX_PER_DELETE });
    for (const d of matched) {
      if (d.kind === "riskReward") throw new DrawingError(501, "UNSUPPORTED", `'${d.tag}' is a risk-reward drawing; display controls do not touch it.`, { tag: d.tag });
      if (marker.set && d.kind !== "hline")
        throw new DrawingError(501, "UNSUPPORTED", `'${d.tag}' is a ${d.kind}; only an hline has a price marker.`, { tag: d.tag, kind: d.kind });
    }

    const key = chart ? `${chart.instrument}|${chart.periodText}` : null;
    const now = new Date(this.now()).toISOString();
    let changed = 0;
    let cleared = 0;
    const updated: AgentDrawing[] = [];
    for (const original of matched) {
      const d: AgentDrawing = { ...original, display: cloneDisplay(original.display) };
      const before = signature(d.display);
      const disp = d.display;
      if (locked.set) disp.locked = locked.value as boolean;
      if (key === null) {
        const clear = (prop: keyof DisplayOverride) => {
          for (const [k, o] of Object.entries(disp.overrides)) {
            if (o[prop] !== undefined) { delete o[prop]; cleared++; }
            if (Object.keys(o).length === 0) delete disp.overrides[k];
          }
        };
        if (visible.set) { disp.visible = visible.value as boolean; clear("visible"); }
        if (marker.set) { disp.priceMarker = marker.value as boolean; clear("priceMarker"); }
        if (layer.set) { disp.layer = layer.value as string; clear("layer"); }
      } else {
        const o: DisplayOverride = disp.overrides[key] ?? {};
        if (visible.set) { if (visible.inherit) delete o.visible; else o.visible = visible.value as boolean; }
        if (marker.set) { if (marker.inherit) delete o.priceMarker; else o.priceMarker = marker.value as boolean; }
        if (layer.set) { if (layer.inherit) delete o.layer; else o.layer = layer.value as string; }
        if (Object.keys(o).length === 0) delete disp.overrides[key]; else disp.overrides[key] = o;
      }
      if (signature(disp) !== before) {
        d.updatedAt = now;
        changed++;
        if (!dryRun) this.agent[this.agent.findIndex((x) => x.tag === d.tag)] = d;
      }
      updated.push(d);
    }
    return {
      updated: updated.sort((a, b) => (a.tag < b.tag ? -1 : 1)).map((d) => ({ tag: d.tag, kind: d.kind, display: wireDisplay(d.display) })),
      scope: chart ? "chart" : "drawing",
      appliedTo: chart ? { instrument: chart.instrument, period: chart.periodText, chartKey: key } : null,
      changed,
      clearedOverrides: cleared,
      dryRun,
    };
  }


  delete(body: unknown): Obj {
    if (!isObj(body)) throw bad("body", "The body must be a JSON object.");
    only(body, ["tags", "filter", "dryRun", "confirmId"]);
    const hasTags = body.tags !== undefined && body.tags !== null;
    const hasFilter = body.filter !== undefined && body.filter !== null;
    if (hasTags === hasFilter) throw bad("tags", "Give exactly one of tags or filter.");
    const agent: AgentDrawing[] = [];
    const user: Obj[] = [];
    if (hasTags) {
      if (!Array.isArray(body.tags) || body.tags.length === 0) throw bad("tags", "'tags' must be a non-empty array.");
      if (body.tags.length > MAX_PER_DELETE) throw new DrawingError(422, "LIMIT_EXCEEDED", `At most ${MAX_PER_DELETE} tags per delete.`, { max: MAX_PER_DELETE });
      for (const tag of new Set<string>(body.tags)) {
        const a = this.agent.find((d) => d.tag === tag);
        if (a) { agent.push(a); continue; }
        const f = this.foreign.find((x) => x.tag === tag);
        if (!f) throw new DrawingError(404, "DRAWING_NOT_FOUND", `No drawing with tag '${tag}'.`, { tag });
        if (f.owner !== "user") throw new DrawingError(403, "INDICATOR_DRAWING", `'${tag}' belongs to an indicator and can never be deleted. Nothing was deleted.`, { tag });
        user.push(f);
      }
    } else {
      const f = body.filter;
      if (!isObj(f)) throw bad("filter", "'filter' must be an object.");
      only(f, ["chartId", "instrument", "kind", "owner", "createdAfter", "createdBefore"], "filter.");
      const owner = f.owner ?? "agent";
      if (!["agent", "user", "agent_and_user"].includes(owner)) throw bad("filter.owner", "filter.owner must be agent, user or agent_and_user.");
      const after = time(f, "createdAfter", "filter.");
      const before = time(f, "createdBefore", "filter.");
      if (!f.chartId && !f.instrument && !f.kind && !after && !before) throw bad("filter", "The filter needs at least one field besides owner.");
      const chart = f.chartId ? this.chartRef(f.chartId) : null;
      if (owner !== "user")
        agent.push(...this.agent.filter((d) =>
          (!chart || this.shows(d, chart)) && (!f.instrument || d.instrument === f.instrument) && (!f.kind || d.kind === f.kind)
          && (!after || Date.parse(d.createdAt) > Date.parse(after)) && (!before || Date.parse(d.createdAt) < Date.parse(before))));
      if (owner !== "agent" && !after && !before)
        user.push(...this.foreign.filter((x) => x.owner === "user" && (!f.chartId || x.chartId === f.chartId)
          && (!f.instrument || x.instrument === f.instrument) && (!f.kind || x.kind === f.kind)));
    }
    if (agent.length + user.length > MAX_PER_DELETE)
      throw new DrawingError(422, "LIMIT_EXCEEDED", `At most ${MAX_PER_DELETE} drawings per delete.`, { max: MAX_PER_DELETE });
    const now = this.now();
    for (const [k, p] of this.pending) if (now > p.expires) this.pending.delete(k);
    const hash = [...agent.map((d) => d.tag), ...user.map((u) => u.tag)].sort().join("\n");
    if (body.dryRun === true) {
      const out: Obj = {
        wouldDelete: [...agent.map((d) => ({ tag: d.tag, owner: "agent", kind: d.kind })), ...user.map((u) => ({ tag: u.tag, owner: "user", kind: u.kind }))],
      };
      if (user.length) {
        out.confirmId = "d_" + randomBytes(4).toString("hex");
        out.confirmExpiresAt = new Date(now + CONFIRM_TTL_MS).toISOString();
        this.pending.set(out.confirmId, { hash, expires: now + CONFIRM_TTL_MS });
      }
      return out;
    }
    if (user.length) {
      const p = typeof body.confirmId === "string" ? this.pending.get(body.confirmId) : undefined;
      if (!p || p.hash !== hash || now > p.expires)
        throw new DrawingError(409, "CONFIRMATION_REQUIRED", "Deleting the trader's hand drawings needs a confirmId from a dry run of the same set, less than 2 minutes old.", { userDrawings: user.length });
      this.pending.delete(body.confirmId);
    }
    this.agent = this.agent.filter((d) => !agent.includes(d));
    this.foreign = this.foreign.filter((x) => !user.includes(x));
    return { deleted: [...agent.map((d) => d.tag), ...user.map((u) => u.tag)], dryRun: false };
  }
}
