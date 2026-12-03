import { createServer, type IncomingMessage, type Server, type ServerResponse } from "node:http";
import type { AddressInfo } from "node:net";
import { randomBytes } from "node:crypto";
import { mkdirSync, rmSync, writeFileSync } from "node:fs";
import { join } from "node:path";
import { FakeSettings, proposalWire, SettingsError, type SettingEntry } from "./settings.js";
import { AlertError, alertWire, FakeAlerts, type FakeAlert, parseConditionSpec, parseSpec, triggeredEvent, type LevelFrom, type Period } from "./alerts.js";
import { ControlError, FakeControl } from "./control.js";
import { DrawingError, FakeDrawings } from "./drawings.js";
import { affected, alertChartKey, annotate, planChartKey } from "./drawing-usage.js";
import { FakeBook, FakeTradeSettings } from "./book.js";
import { GoldenData, WorldData, type FakeData } from "./data.js";
import { golden } from "./golden.js";
import { FakeLedger, TradeError } from "./ledger.js";
import { FakeNotices } from "./notices.js";
import { DropResponse, FakeTrade } from "./trade.js";
import { parseWorld, offsetOf, type World } from "./world.js";
import { everyToolName } from "../tools/names.js";
import { adaptersWire, FakePlans, historyWire, PlanError, planWire, type FakePlan, type HostChartReading } from "./plans.js";
import { EVENT_TYPES, FakeState } from "./state.js";

/** Thrown inside handlers; becomes an error envelope. */
export class FakeHttpError extends Error {
  constructor(
    public status: number,
    public code: string,
    message: string,
    public retryable = false,
    public details?: unknown,
  ) {
    super(message);
  }
}

export interface FakeRequest {
  method: string;
  path: string;
  query: URLSearchParams;
  params: Record<string, string>;
  body: unknown;
}

export type FakeHandler = (req: FakeRequest, bridge: FakeBridge) => unknown | Promise<unknown>;

export interface FakeBridgeOptions {
  port?: number;
  /** Folder for session.json; default: NT8BRIDGE_DIR / %LOCALAPPDATA%\NT8AgentBridge (same rule as the client). */
  dir?: string;
  token?: string;
  /** Turns a mechanism on or off (off → 501 UNSUPPORTED, like a failed probe). Default: the status golden. */
  features?: Partial<Record<"indicatorParameter" | "indicatorVisibility" | "chartPeriod" | "chartTemplate" | "alertTick" | "alertBarClose", boolean>>;
  /** Clock for the alert book (tests). Default: Date.now. */
  now?: () => number;
  /** Platform settings (API.md §5.7, T-057): the owner's allow-list and the saved values. Absent = none chosen yet (T-055): 501. */
  settings?: { entries: SettingEntry[]; values: Record<string, string | null> };
  /**
   * WP-B1 (DRAFT D-062 to D-069): a world (src/fake/world.ts; `--world <path>`): charts, indicators, accounts, positions, orders, the ceiling, the
   * daily-loss settings and faults. The reads then come from the book, and the trade routes work. Absent = today's goldens, and the trade routes answer 501.
   */
  world?: World | Record<string, unknown>;
}

/** Routes that still answer while the Agent switch is off (core Routes.AnswerWhilePaused, D-039). */
export const ANSWER_WHILE_PAUSED = ["GET /v1/status", "POST /v1/agent/pause", "POST /v1/plans/disarm-all", "POST /v1/ultra/off"];
const PAUSED_MESSAGE =
  "The agent is switched off (NinjaTrader: Agent Bridge > Controls). Nothing can be read or changed until the trader switches it on there.";

const PERIOD_TYPES = ["Tick", "Volume", "Range", "Second", "Minute", "Day", "Week"];

export function parsePeriodText(text: string | null): { type: string; value: number } {
  const m = /^\s*(\d+)\s+([A-Za-z]+)\s*$/.exec(text ?? "");
  const type = m ? PERIOD_TYPES.find((t) => t.toLowerCase() === m[2].toLowerCase()) : undefined;
  if (!m || !type || Number(m[1]) < 1)
    throw new FakeHttpError(400, "INVALID_ARGUMENT", "period must look like '30 Second', '1 Minute' or '5 Minute'.", false, { field: "period" });
  return { type, value: Number(m[1]) };
}

function intParam(q: URLSearchParams, name: string, def: number, min: number, max: number, limitCode = "LIMIT_EXCEEDED"): number {
  const raw = q.get(name);
  if (raw === null) return def;
  const n = Number(raw);
  if (!Number.isInteger(n)) throw new FakeHttpError(400, "INVALID_ARGUMENT", `${name} must be an integer.`, false, { field: name });
  if (n < min) throw new FakeHttpError(400, "INVALID_ARGUMENT", `${name} must be ≥ ${min}.`, false, { field: name });
  if (n > max)
    throw limitCode === "LIMIT_EXCEEDED"
      ? new FakeHttpError(422, "LIMIT_EXCEEDED", `${name} must be ≤ ${max}.`, false, { field: name, max })
      : new FakeHttpError(400, "INVALID_ARGUMENT", `${name} must be ≤ ${max}.`, false, { field: name });
  return n;
}

/**
 * A stand-in for the NinjaTrader AddOn: same routes, guards, envelopes and error codes (API.md), with fake data from
 * shared/vectors/wire. Phase 1 read routes only; later phases add routes with addRoute().
 */
export class FakeBridge {
  readonly state = new FakeState();
  /** The data behind the read routes: the goldens, or a world's book (WP-B1). */
  readonly data: FakeData;
  readonly world: World | null;
  readonly book: FakeBook;
  readonly tradeSettings: FakeTradeSettings;
  readonly ledger: FakeLedger;
  readonly notices: FakeNotices;
  /** Null without a world: the trade routes then answer 501 UNSUPPORTED. */
  readonly trade: FakeTrade | null;
  readonly control: FakeControl;
  readonly drawings: FakeDrawings;
  readonly alerts: FakeAlerts;
  readonly plans: FakePlans;
  readonly settings: FakeSettings;
  readonly token: string;
  port = 0;
  private server: Server | undefined;
  private routes: Array<{ method: string; parts: string[]; handler: FakeHandler }> = [];
  private sessionFile: string | undefined;
  /** The Controls tab switches (D-039). Only the test hooks below switch them on, as only the trader's window does. */
  readonly switches = { agent: true, plans: true, orders: "dry" as "dry" | "sim", manage: "dry" as "dry" | "sim" };

  /** The clock: the test's, else the world's (fixed unless it says otherwise), else the real one. */
  private readonly clock: () => number;

  constructor(private readonly opts: FakeBridgeOptions = {}) {
    this.token = opts.token ?? randomBytes(32).toString("hex");
    this.world = opts.world ? parseWorld(opts.world) : null;
    const wc = this.world?.clock;
    const base = wc ? Date.parse(wc.now) : 0;
    const started = Date.now();
    this.clock = opts.now ?? (wc ? (wc.fixed === false ? () => base + (Date.now() - started) : () => base) : () => Date.now());
    if (this.world?.settings.switches) Object.assign(this.switches, this.world.settings.switches);
    this.book = new FakeBook(this.world, this.clock, (type, data) => this.state.emit(type, data, new Date(this.clock()).toISOString()));
    this.tradeSettings = new FakeTradeSettings(this.world);
    this.ledger = new FakeLedger(this.clock);
    this.control = new FakeControl((chartId) => this.data.indicatorSeed(chartId));
    this.alerts = new FakeAlerts(this.clock);
    this.plans = new FakePlans(this.clock, this.planWorld(), (data) => this.state.emit("plan.changed", data));
    this.plans.plansOn = () => this.switches.plans;
    this.settings = new FakeSettings(opts.settings?.entries ?? null, opts.settings?.values ?? {}, this.clock);
    this.data = this.world
      ? new WorldData(
          this.world,
          this.book,
          this.tradeSettings,
          this.clock,
          () => ({ ...this.switches }),
          () => ({ draft: this.plans.all().filter((p) => p.state === "draft").length, armed: this.plans.all().filter((p) => p.state === "armed").length }),
          (chartId, fallback) => this.control.periodOf(chartId, fallback),
          () => this.alerts.activeCount,
        )
      : new GoldenData();
    this.drawings = new FakeDrawings((chartId) => {
      const c = this.chartInfo(chartId);
      return { chartId, instrument: c.instrument, periodText: `${c.period.value} ${c.period.type}` };
    });
    this.notices = new FakeNotices(this.clock, everyToolName);
    this.trade = this.world
      ? new FakeTrade({
          now: this.clock,
          offset: () => offsetOf(this.world!.clock?.now ?? "+00:00"),
          book: this.book,
          settings: this.tradeSettings,
          ledger: this.ledger,
          plans: this.plans,
          switches: this.switches,
          readyChart: (chartId) => this.readyChart(chartId),
          barsOf: (chartId) => this.chartBars(chartId),
          plotValue: (chartId, indicator, plot) => this.plotValue(chartId, indicator, plot),
          emit: (type, data) => this.state.emit(type, data, new Date(this.clock()).toISOString()),
        })
      : null;
    this.trade?.configureFaults(this.world?.faults?.dropResponseAfterExecute ?? [], this.world?.faults?.restartBetween === true, () => this.restartForTest());
    this.addPhase1();
    this.addPhase2();
    this.addPhase3();
    this.addAlerts();
    this.addSettings();
    this.addPlans();
    this.addSwitches();
    this.addTrade();
    if (!this.world) for (const e of golden("events").events) this.state.emit(e.type, e.data, e.time);
    for (const e of this.world?.events ?? []) this.state.emit(e.type, e.data, new Date(this.clock()).toISOString());
  }

  /** Registers a route like "GET /v1/charts/{chartId}". Later registrations of the same route replace earlier ones. */
  addRoute(route: string, handler: FakeHandler): void {
    const [method, path] = route.split(" ");
    const parts = path.split("/").filter(Boolean);
    this.routes = this.routes.filter((r) => !(r.method === method && r.parts.join("/") === parts.join("/")));
    this.routes.push({ method, parts, handler });
  }

  /** Every registered route, as "METHOD /v1/…" (tests). */
  routeList(): string[] {
    return this.routes.map((r) => `${r.method} /${r.parts.join("/")}`);
  }

  /** The headers of the latest request (tests: X-NT8Bridge-Profile, X-NT8Bridge-Tool). */
  lastRequestHeaders: Record<string, string | string[] | undefined> = {};

  async start(): Promise<number> {
    this.server = createServer((req, res) => void this.handle(req, res));
    await new Promise<void>((resolve, reject) => {
      this.server!.once("error", reject);
      this.server!.listen(this.opts.port ?? 0, "127.0.0.1", () => resolve());
    });
    this.port = (this.server.address() as AddressInfo).port;
    const dir = this.opts.dir ?? defaultDir();
    mkdirSync(dir, { recursive: true });
    this.sessionFile = join(dir, "session.json");
    writeFileSync(
      this.sessionFile,
      JSON.stringify({ port: this.port, token: this.token, pid: process.pid, startedAt: new Date().toISOString(), apiVersion: "1.0" }, null, 2),
    );
    return this.port;
  }

  async close(): Promise<void> {
    if (this.sessionFile) rmSync(this.sessionFile, { force: true });
    this.sessionFile = undefined;
    if (this.server) {
      this.server.closeAllConnections();
      await new Promise<void>((r) => this.server!.close(() => r()));
    }
    this.server = undefined;
  }

  private async handle(req: IncomingMessage, res: ServerResponse): Promise<void> {
    this.state.requestCount++;
    this.lastRequestHeaders = { ...req.headers };
    const send = (status: number, body: unknown) => {
      const text = JSON.stringify(body);
      res.writeHead(status, { "Content-Type": "application/json; charset=utf-8", "Content-Length": Buffer.byteLength(text), Connection: "close" });
      res.end(text);
    };
    const fail = (e: FakeHttpError) =>
      send(e.status, { ok: false, error: { code: e.code, message: e.message, retryable: e.retryable, ...(e.details !== undefined ? { details: e.details } : {}) } });
    try {
      if (req.headers.origin !== undefined) throw new FakeHttpError(403, "FORBIDDEN_ORIGIN", "Requests from a browser are not allowed.");
      const host = req.headers.host ?? "";
      if (host !== `127.0.0.1:${this.port}` && host.toLowerCase() !== `localhost:${this.port}`)
        throw new FakeHttpError(403, "FORBIDDEN_HOST", `Host must be 127.0.0.1:${this.port} or localhost:${this.port}.`);
      if (req.headers.authorization !== `Bearer ${this.token}`) throw new FakeHttpError(401, "UNAUTHORIZED", "Missing or wrong access key.");

      const chunks: Buffer[] = [];
      for await (const c of req) chunks.push(c as Buffer);
      const raw = Buffer.concat(chunks).toString("utf8");
      if (raw.length > 256 * 1024) throw new FakeHttpError(413, "PAYLOAD_TOO_LARGE", "Request body larger than 256 KB.");
      let body: unknown = undefined;
      if (raw.length > 0) {
        try {
          body = JSON.parse(raw);
        } catch {
          throw new FakeHttpError(400, "INVALID_ARGUMENT", "Body is not valid JSON.");
        }
      }

      const url = new URL(req.url ?? "/", `http://127.0.0.1:${this.port}`);
      const parts = url.pathname.split("/").filter(Boolean);
      let best: { handler: FakeHandler; params: Record<string, string>; literals: number; route: string } | undefined;
      for (const r of this.routes) {
        if (r.method !== req.method || r.parts.length !== parts.length) continue;
        const params: Record<string, string> = {};
        let ok = true;
        let literals = 0;
        r.parts.forEach((p, i) => {
          if (p.startsWith("{")) params[p.slice(1, -1)] = decodeURIComponent(parts[i]);
          else if (p === parts[i]) literals++;
          else ok = false;
        });
        if (ok && (!best || literals > best.literals)) best = { handler: r.handler, params, literals, route: r.parts.join("/") };
      }
      if (!best) throw new FakeHttpError(404, "NOT_FOUND", `No route ${req.method} ${url.pathname}.`);
      if (!this.switches.agent && !ANSWER_WHILE_PAUSED.includes(`${req.method} /${best.route}`))
        throw new FakeHttpError(423, "AGENT_PAUSED", PAUSED_MESSAGE);
      const data = await best.handler({ method: req.method ?? "GET", path: url.pathname, query: url.searchParams, params: best.params, body }, this);
      send(200, { ok: true, data: data ?? null, meta: { bridgeTime: new Date().toISOString(), apiVersion: "1.0" } });
    } catch (e) {
      if (e instanceof DropResponse) req.socket.destroy(); // the action ran, the answer never goes out (fault dropResponseAfterExecute / restartBetween)
      else if (e instanceof DrawingError || e instanceof ControlError || e instanceof AlertError || e instanceof PlanError || e instanceof SettingsError || e instanceof TradeError) fail(new FakeHttpError(e.status, e.code, e.message, false, e.details));
      else if (e instanceof FakeHttpError) fail(e);
      else fail(new FakeHttpError(500, "INTERNAL", "Internal error. See the bridge log."));
    }
  }

  // ---------------------------------------------------------------- controls (D-039, API.md §5.10)

  private addSwitches(): void {
    const emptyBody = (body: unknown) => {
      if (body === undefined) return;
      if (typeof body !== "object" || body === null || Array.isArray(body))
        throw new FakeHttpError(400, "INVALID_ARGUMENT", "The body must be {}.", false, { field: "body" });
      const k = Object.keys(body)[0];
      if (k !== undefined) throw new FakeHttpError(400, "INVALID_ARGUMENT", `Unknown field '${k}'.`, false, { field: k });
    };
    this.addRoute("POST /v1/agent/pause", (r) => {
      emptyBody(r.body);
      const disarmed = this.switches.plans ? this.plans.disarmAll().length : 0;
      this.switches.agent = false;
      this.switches.plans = false;
      return { switches: { ...this.switches }, disarmed };
    });
    this.addRoute("POST /v1/plans/disarm-all", (r) => {
      emptyBody(r.body);
      const disarmed = this.switches.plans ? this.plans.disarmAll().length : 0;
      this.switches.plans = false;
      return { switches: { ...this.switches }, disarmed };
    });
    // D-060: the fake has no Ultra switch of its own; it is always off here.
    this.addRoute("POST /v1/ultra/off", (r) => {
      emptyBody(r.body);
      return { ultra: false, wasOn: false };
    });
  }

  /** The trader's click on Agent: on (window only; no route does this). */
  resumeAgentForTest(): void {
    this.switches.agent = true;
  }

  /** The trader's click on Plans: on (window only). Refused while the Agent is off, as in core Switches.TurnPlansOn. */
  plansOnForTest(): void {
    if (!this.switches.agent) throw new Error("plansOnForTest: switch the Agent on first");
    this.switches.plans = true;
  }

  // ---------------------------------------------------------------- phase 1 (read)

  chartInfo(chartId: string): any {
    const c = this.data.charts().find((x: any) => x.chartId === chartId);
    if (!c) throw new FakeHttpError(404, "CHART_NOT_FOUND", `No chart ${chartId}.`, false, { chartId });
    return c;
  }

  /** A chart that exists and has a ready helper, else the matching error. */
  readyChart(chartId: string): any {
    const c = this.chartInfo(chartId);
    if (c.helper === "missing")
      throw new FakeHttpError(409, "HELPER_MISSING", `Chart ${chartId} has no Agent Bridge helper indicator.`, false, { chartId });
    if (c.helper === "loading") throw new FakeHttpError(409, "CHART_LOADING", "Chart is loading.", true, { retryAfterMs: 500 });
    return c;
  }

  private account(q: URLSearchParams): string | null {
    const a = q.get("account");
    if (a !== null && !this.data.accounts().accounts.some((x: any) => x.name === a))
      throw new FakeHttpError(404, "ACCOUNT_NOT_FOUND", `No account ${a}.`, false, { account: a });
    return a;
  }

  // ---------------------------------------------------------------- phase 2 (drawings, API.md §5.5)

  private addPhase2(): void {
    this.addRoute("GET /v1/charts/{chartId}/drawings", (r) => {
      this.readyChart(r.params.chartId);
      const owner = r.query.get("owner") ?? "all";
      if (!["agent", "user", "indicator", "all"].includes(owner))
        throw new FakeHttpError(400, "INVALID_ARGUMENT", "owner must be agent, user, indicator or all.", false, { field: "owner" });
      return this.drawings.list(r.params.chartId, owner);
    });
    this.addRoute("POST /v1/drawings", (r) => {
      const b = r.body as any;
      if (b && typeof b === "object" && typeof b.chartId === "string") this.readyChart(b.chartId);
      return this.drawings.create(r.body);
    });
    this.addRoute("PATCH /v1/drawings/{tag}", (r) => this.drawings.patch(r.params.tag, r.body));
    this.addRoute("POST /v1/drawings/delete", (r) => this.drawings.delete(r.body));
    this.addRoute("POST /v1/drawings/display", (r) => {
      const res = this.drawings.setDisplay(r.body);
      // D-070 item 5: plans and alerts read the drawing, not its picture. Say which ones use what was just changed, and
      // whether a level is now hidden where they read it (for a dry run: where it would be).
      const shown = new Map<string, any>(res.updated.map((u: any) => [u.tag, u.display]));
      const displayOf = (tag: string) => shown.get(tag) ?? this.drawings.displayOf(tag);
      const tags = new Set<string>(shown.keys());
      const open = ["draft", "armed", "held", "triggered"];
      const plans = this.plans.all().filter((p) => open.includes(p.state)).map((p) => {
        const w = planWire(p);
        return { id: p.planId, idKey: "planId" as const, state: p.state, wire: w, chartKey: planChartKey(w) };
      });
      const alerts = this.alerts.list(null).filter((a) => a.state === "active").map((a) => {
        const w = alertWire(a);
        return { id: a.alertId, idKey: "alertId" as const, state: a.state, wire: w, chartKey: alertChartKey(w) };
      });
      return { ...res, affectedPlans: affected(plans, tags, displayOf), affectedAlerts: affected(alerts, tags, displayOf) };
    });
  }

  /** D-070 item 5: a plan or alert read carries levelHidden/hiddenLevels when a drawing it uses is hidden on the chart it reads from. */
  private pw(p: FakePlan): Record<string, unknown> {
    const w = planWire(p);
    return annotate(w, planChartKey(w), (tag) => this.drawings.displayOf(tag));
  }

  private aw(a: FakeAlert): Record<string, unknown> {
    const w = alertWire(a);
    return annotate(w, alertChartKey(w), (tag) => this.drawings.displayOf(tag));
  }

  private feature(name: string): boolean {
    // Default: what the status golden says (the probe P9 results); a constructor option overrides it.
    const override = (this.opts.features as Record<string, boolean | undefined> | undefined)?.[name];
    return override ?? golden("status").features[name] === true;
  }

  // ---------------------------------------------------------------- phase 3 (live chart control, API.md §5.6)

  private addPhase3(): void {
    const gate = (name: string) => {
      if (!this.feature(name))
        throw new FakeHttpError(501, "UNSUPPORTED", "This works in no known way on this NinjaTrader build (probe P9).", false, { probe: "P9" });
    };
    this.addRoute("POST /v1/charts/{chartId}/indicators/{indicatorId}/parameters", (r) => {
      gate("indicatorParameter");
      this.readyChart(r.params.chartId);
      return this.control.setParameter(r.params.chartId, r.params.indicatorId, r.body);
    });
    this.addRoute("POST /v1/charts/{chartId}/indicators/{indicatorId}/visibility", (r) => {
      gate("indicatorVisibility");
      this.readyChart(r.params.chartId);
      return this.control.setVisible(r.params.chartId, r.params.indicatorId, r.body);
    });
    this.addRoute("POST /v1/charts/{chartId}/period", (r) => {
      gate("chartPeriod");
      this.readyChart(r.params.chartId);
      this.control.setPeriod(r.params.chartId, r.body);
      return this.chartWithState(r.params.chartId);
    });
    this.addRoute("GET /v1/templates/chart", () => ({ templates: this.control.templates }));
    this.addRoute("POST /v1/charts/{chartId}/template", (r) => {
      gate("chartTemplate");
      this.readyChart(r.params.chartId);
      this.control.applyTemplate(r.body);
      return this.chartWithState(r.params.chartId);
    });
  }

  // ---------------------------------------------------------------- agent execution (DRAFT D-062 to D-069, API.md §5.11)

  /**
   * One route per new operation (spec §6.3). They exist only with a world (else 501), none answers while the Agent is off (they are not in
   * ANSWER_WHILE_PAUSED), and none depends on the account kind. Every order is the book's: the real order calls will live in OrderGateway.cs.
   */
  private addTrade(): void {
    const needsWorld = (): FakeTrade => {
      if (!this.trade) throw new FakeHttpError(501, "UNSUPPORTED", "The fake bridge has no trade world: start it with --world (or pass a world to FakeBridge).", false, { needs: "world" });
      return this.trade;
    };
    const ops: Array<[string, "arm_plan" | "enter_position" | "scale_in_position" | "scale_out_position" | "close_position" | "flatten_account" | "cancel_order" | "move_stop"]> = [
      ["POST /v1/trade/enter", "enter_position"],
      ["POST /v1/trade/scale-in", "scale_in_position"],
      ["POST /v1/trade/scale-out", "scale_out_position"],
      ["POST /v1/trade/close", "close_position"],
      ["POST /v1/trade/flatten", "flatten_account"],
      ["POST /v1/trade/cancel-order", "cancel_order"],
      ["POST /v1/trade/move-stop", "move_stop"],
    ];
    for (const [route, op] of ops) this.addRoute(route, (r) => needsWorld().run(op, route, r.body));
    this.addRoute("POST /v1/plans/{planId}/arm", (r) => {
      const t = needsWorld();
      const b = (typeof r.body === "object" && r.body !== null ? r.body : {}) as Record<string, unknown>;
      return t.run("arm_plan", "POST /v1/plans/{planId}/arm", { ...b, planId: r.params.planId });
    });
    this.addRoute("POST /v1/plans/{planId}/reject", (r) => ({ plan: this.pw(this.plans.rejectByAgent(r.params.planId, r.body)) }));
    this.addRoute("GET /v1/trade/results/{requestId}", (r) => needsWorld().result(r.params.requestId));
    this.addRoute("POST /v1/notices", (r) => this.notices.send(r.body));
  }

  /** Test hook: a closed bar reaches the armed management plans of a chart (standing conditional exits, PLANS.md §10). */
  feedBarForPlans(chartId: string, bar: { open: number; high: number; low: number; close: number }): string[] {
    return this.trade?.onBarClose(chartId, bar) ?? [];
  }

  /** Test hook: the fills that were deferred past a call's wait budget (World.fills.delayMs) happen now. */
  flushFills(): number {
    return this.trade?.flushScheduled() ?? 0;
  }

  /**
   * Test hook (also the fault `restartBetween`): a NinjaTrader or bridge restart. Settings, the ceiling, daily-loss records, drafts and the
   * ledger persist; armed and held plans are disarmed BRIDGE_RESTARTED (a triggered one fails INTERRUPTED); in-flight ledger rows become unknown
   * BRIDGE_RESTARTED; event cursors answer gap: true. Positions and orders are NinjaTrader's own and stay.
   */
  restartForTest(): void {
    this.plans.restart();
    this.ledger.restart();
    this.state.resetForRestart();
  }

  /** The window's Settings tab (test hook; no route and no tool reaches it): the contract ceiling, null = none. */
  setCeilingForTest(n: number | null): void {
    this.tradeSettings.maxQtyCeiling = n;
  }

  /** The closed bars of a chart: from the world, or the golden. */
  chartBars(chartId: string): Array<[string, number, number, number, number, number]> {
    return this.data.bars(chartId).bars;
  }

  /** The latest value of an indicator plot of a chart (the world's), or null. */
  plotValue(chartId: string, indicator: string, plot: string): number | null {
    const v = this.data.indicatorValues(chartId);
    const ind = (v.indicators as any[]).find((i) => i.name === indicator);
    const values: Array<number | null> = ind?.plots.find((p: any) => p.name === plot)?.values ?? [];
    for (let i = values.length - 1; i >= 0; i--) if (values[i] !== null) return values[i];
    return null;
  }

  // ---------------------------------------------------------------- price alerts (API.md §5.9, D-035)

  /** Ready charts of this instrument (and period): what would feed an alert on the real bridge. */
  private feeds(instrument: string, period: Period | null): any[] {
    return this.data.charts().filter(
      (c: any) =>
        c.helper === "ready" &&
        c.instrument === instrument &&
        (period === null || (this.control.periodOf(c.chartId, c.period).type === period.type && this.control.periodOf(c.chartId, c.period).value === period.value)),
    );
  }

  /**
   * D-046: finds levelFrom's line the way the AddOn does (T-127) and reads its value now. Indicators come from the
   * chart and indicator-values goldens (chart c1 only); drawings from the fake's drawings. Fib price = the chart's
   * label: second anchor + (first − second) × percent / 100 (PROBES §P12).
   */
  private resolveLine(lf: LevelFrom, instrument: string): { value: number; period: Period } {
    const c = this.readyChart(lf.chartId);
    if (c.instrument !== instrument)
      throw new FakeHttpError(400, "INVALID_ARGUMENT", `Chart ${lf.chartId} shows ${c.instrument}, not ${instrument}.`, false, { field: "levelFrom.chartId" });
    const period: Period = this.control.periodOf(c.chartId, c.period);
    if ("indicator" in lf) {
      const all: any[] = this.control.indicatorsOf(lf.chartId);
      let found = all.filter((i) => i.name === lf.indicator);
      if (found.length === 0)
        throw new FakeHttpError(404, "INDICATOR_NOT_FOUND", `No indicator '${lf.indicator}' on ${lf.chartId}. On it: ${all.map((i) => i.name).join(", ") || "none"}.`, false, { indicator: lf.indicator });
      for (const [k, v] of Object.entries(lf.params ?? {})) found = found.filter((i) => i.parameters.some((p: any) => p.name === k && p.value === v));
      if (found.length !== 1)
        throw new FakeHttpError(400, "INVALID_ARGUMENT", `${found.length === 0 ? "No" : found.length} '${lf.indicator}' match these params: ${found.length === 0 ? "check get_chart" : "add params to pick one"}.`, false, {
          field: "levelFrom.params",
          matches: found.map((i) => ({ indicatorId: i.indicatorId, displayName: i.displayName })),
        });
      const ind = found[0];
      if (!ind.plots.includes(lf.plot))
        throw new FakeHttpError(400, "INVALID_ARGUMENT", `'${lf.indicator}' has no plot '${lf.plot}'. Its plots: ${ind.plots.join(", ")}.`, false, { field: "levelFrom.plot" });
      const values = this.data.indicatorValues(lf.chartId).indicators.find((i: any) => i.indicatorId === ind.indicatorId)?.plots.find((p: any) => p.name === lf.plot)?.values ?? [];
      const last = [...values].reverse().find((v: number | null) => v !== null);
      return { value: last ?? Number.NaN, period };
    }
    const d = (this.drawings.list(lf.chartId, "all").drawings as any[]).find((x) => x.tag === lf.drawing);
    if (!d) throw new FakeHttpError(404, "DRAWING_NOT_FOUND", `No drawing '${lf.drawing}' on ${lf.chartId}.`, false, { tag: lf.drawing });
    const prices: number[] = d.anchors ? d.anchors.map((a: any) => a.price).filter((p: any) => typeof p === "number") : [d.price, d.top, d.bottom].filter((p) => typeof p === "number");
    if ("edge" in lf) {
      const v = lf.edge === "top" ? d.top ?? Math.max(...prices) : lf.edge === "bottom" ? d.bottom ?? Math.min(...prices) : d.price ?? prices[0];
      return { value: v, period };
    }
    if (d.kind !== "fibRetracement")   // fib extensions: not in v1 (the AddOn reads retracements only)
      throw new FakeHttpError(400, "INVALID_ARGUMENT", `${lf.drawing} is a ${d.kind}, not a fib retracement: use edge.`, false, { field: "levelFrom.fibLevel" });
    const levels = [0, 23.6, 38.2, 50, 61.8, 76.4, 100];
    if (!levels.includes(lf.fibLevel))
      throw new FakeHttpError(400, "INVALID_ARGUMENT", `${lf.drawing} has no ${lf.fibLevel} % level. Its levels: ${levels.join(", ")}.`, false, { field: "levelFrom.fibLevel" });
    return { value: Number((prices[1] + ((prices[0] - prices[1]) * lf.fibLevel) / 100).toFixed(6)), period };
  }

  /** API.md §5.7 (T-057): read allow-listed values and record proposals; no route decides or applies. */
  private addSettings(): void {
    this.addRoute("GET /v1/settings", (r) => this.settings.settings(r.query.get("kind")));
    this.addRoute("GET /v1/settings/proposals", (r) => ({ proposals: this.settings.listProposals(r.query.get("status")).map(proposalWire) }));
    this.addRoute("POST /v1/settings/proposals", (r) => ({ proposal: proposalWire(this.settings.propose(r.body)) }));
  }

  private addAlerts(): void {
    this.addRoute("GET /v1/alerts", (r) => ({ alerts: this.alerts.list(r.query.get("state")).map((a) => this.aw(a)) }));
    this.addRoute("POST /v1/alerts", (r) => {
      const spec = parseSpec(r.body);
      if (this.data.instrument(spec.instrument) === undefined)
        throw new FakeHttpError(404, "INSTRUMENT_NOT_FOUND", `No instrument ${spec.instrument}.`, false, { instrument: spec.instrument });
      const feature = spec.on === "tick" ? "alertTick" : "alertBarClose";
      if (!this.feature(feature))
        throw new FakeHttpError(501, "UNSUPPORTED", `on=${spec.on} alerts work in no known way on this NinjaTrader build yet (probe P11).`, false, { probe: "P11" });
      const inst = this.data.instrument(spec.instrument)!;
      const feeds = this.feeds(spec.instrument, spec.period);
      let lastPrice: number | null = null;
      let lastBarTime: number | null = null;
      if (spec.on === "tick") lastPrice = inst.lastPrice;
      else if (feeds.length > 0) {
        const bars = golden("bars");
        const closed = bars.lastIsForming ? bars.bars[bars.bars.length - 2] : bars.bars[bars.bars.length - 1];
        lastPrice = closed[4];
        lastBarTime = Date.parse(closed[0]);
      }
      // A tick alert needs no chart on the real bridge (PROBES §P11 feed B, T-093): it is always watching.
      const watching = spec.on === "tick" ? true : feeds.length > 0;
      const line = spec.levelFrom !== null ? this.resolveLine(spec.levelFrom, spec.instrument) : undefined;
      const { alert, notes } = this.alerts.create(spec, inst.tickSize, lastPrice, lastBarTime, watching, line);
      return { alert: this.aw(alert), notes };
    });
    this.addRoute("POST /v1/alerts/conditions", (r) => {
      const spec = parseConditionSpec(r.body);
      if (this.data.instrument(spec.instrument) === undefined)
        throw new FakeHttpError(404, "INSTRUMENT_NOT_FOUND", `No instrument ${spec.instrument}.`, false, { instrument: spec.instrument });
      if (!this.feature("alertBarClose"))
        throw new FakeHttpError(501, "UNSUPPORTED", "Condition alerts are judged at bar close, which works in no known way on this NinjaTrader build yet (probe P11).", false, { probe: "P11" });
      const c = this.readyChart(spec.chartId);
      if (c.instrument !== spec.instrument)
        throw new FakeHttpError(400, "INVALID_ARGUMENT", `Chart ${spec.chartId} shows ${c.instrument}, not ${spec.instrument}.`, false, { field: "chartId" });
      return { alert: this.aw(this.alerts.createCondition(spec, this.control.periodOf(c.chartId, c.period))) };
    });
    this.addRoute("DELETE /v1/alerts/{alertId}", (r) => ({ alert: this.aw(this.alerts.remove(r.params.alertId)) }));
  }

  // ---------------------------------------------------------------- plans, draft side (API.md §5.8, D-001, D-019)

  /** The platform as the plan store sees it, from the wire goldens. */
  private planWorld() {
    const self = this;
    const firstInstrument = () => (self.world ? self.world.instruments[0].fullName : golden("instrument").fullName);
    const inst = () => self.data.instrument(firstInstrument())!;
    const closed = () => {
      const bars = self.world ? self.data.bars(self.world.charts.find((c) => c.helper === "ready")?.chartId ?? self.world.charts[0]?.chartId ?? "c1") : golden("bars");
      return bars.lastIsForming ? bars.bars[bars.bars.length - 2] : bars.bars[bars.bars.length - 1];
    };
    return {
      accountKind: (name: string) => self.data.accounts().accounts.find((a: any) => a.name === name)?.kind as string | undefined,
      get tickSize() {
        return inst().tickSize as number;
      },
      get pointValue() {
        return inst().pointValue as number;
      },
      get lastPrice() {
        return inst().lastPrice as number;
      },
      get lastClosedBarTime() {
        const c = closed();
        return c ? (c[0] as string) : null;
      },
      position: (account: string, instrument: string) =>
        self.data
          .positions()
          .positions.filter((p: any) => p.account === account && p.instrument === instrument)
          .reduce((n: number, p: any) => n + (p.side === "long" ? p.qty : -p.qty), 0),
      readyChart: (chartId: string) => void this.readyChart(chartId),
      // T-139: the chart as the bridge reads it now. The period is the chart's own, or the one set_chart_period gave it.
      hostChart: (chartId: string): HostChartReading => {
        const c = self.data.charts().find((x: any) => x.chartId === chartId);
        if (!c) return { status: "notOpen" };
        if (c.helper !== "ready") return { status: "helperNotReady" };
        const p = self.control.periodOf(c.chartId, c.period);
        return { status: "ready", instrument: c.instrument as string, period: { type: p.type, value: p.value } };
      },
    };
  }

  /** No route arms, continues or triggers a plan: that is the trader's window and the engine (test hooks on `plans`). */
  private addPlans(): void {
    this.addRoute("GET /v1/adapters", () => adaptersWire());
    this.addRoute("GET /v1/plans", (r) => ({ plans: this.plans.list(r.query.get("state")).map((p) => this.pw(p)) }));
    this.addRoute("GET /v1/plans/{planId}", (r) => {
      const p = this.plans.find(r.params.planId);
      return { plan: this.pw(p), history: historyWire(p) };
    });
    this.addRoute("POST /v1/plans", (r) => {
      const { plan, issues } = this.plans.create(r.body);
      return { plan: this.pw(plan), issues, ...(r.query.get("ultra") === "1" ? { ultra: { armed: false, reason: "Ultra is off: the trader switches it on in the Settings tab." } } : {}) };
    });
    this.addRoute("PUT /v1/plans/{planId}", (r) => {
      const { plan, issues } = this.plans.replace(r.params.planId, r.body);
      return { plan: this.pw(plan), issues, ...(r.query.get("ultra") === "1" ? { ultra: { armed: false, reason: "Ultra is off: the trader switches it on in the Settings tab." } } : {}) };
    });
    this.addRoute("DELETE /v1/plans/{planId}", (r) => ({ deleted: this.plans.delete(r.params.planId) }));
    this.addRoute("POST /v1/plans/{planId}/disarm", (r) => ({ plan: this.pw(this.plans.disarmByAgent(r.params.planId, r.body)) }));
    this.addRoute("POST /v1/plans/check", (r) => this.plans.check(r.body));
  }

  /** Test hook (not an HTTP route): a trade of `instrument` reaches the alert book; fired alerts become events. */
  feedPrice(instrument: string, price: number): string[] {
    const fired = this.alerts.onPrice(instrument, price);
    for (const a of fired) this.state.emit("alert.triggered", triggeredEvent(a));
    return fired.map((a) => a.alertId);
  }

  /** Test hook (not an HTTP route): a closed bar of `instrument` and `period`. */
  feedBarClose(instrument: string, period: Period, barTime: number, close: number): string[] {
    const fired = this.alerts.onBarClose(instrument, period, barTime, close);
    for (const a of fired) this.state.emit("alert.triggered", triggeredEvent(a));
    return fired.map((a) => a.alertId);
  }

  /** A chart object with the period the control routes set. */
  private chartWithState(chartId: string): any {
    const c = this.chartInfo(chartId);
    return { ...c, period: this.control.periodOf(chartId, c.period) };
  }

  private addPhase1(): void {
    this.addRoute("GET /v1/status", () => {
      const s = this.data.status();
      for (const k of Object.keys(this.opts.features ?? {})) s.features[k] = this.feature(k);
      s.alerts.active = this.alerts.activeCount;
      s.switches = { ...this.switches };
      return s;
    });
    this.addRoute("GET /v1/charts", () => {
      return { charts: this.data.charts().map((c: any) => ({ ...c, period: this.control.periodOf(c.chartId, c.period) })) };
    });
    this.addRoute("GET /v1/charts/{chartId}", (r) => {
      this.readyChart(r.params.chartId);
      const state: any = this.data.world ? { chart: null, indicators: [], drawings: { agent: 0, manual: 0, indicator: 0 } } : golden("chart");
      state.chart = this.chartWithState(r.params.chartId);
      state.indicators = this.control.indicatorsOf(r.params.chartId);
      return state;
    });
    this.addRoute("GET /v1/charts/{chartId}/bars", (r) => {
      const c = this.readyChart(r.params.chartId);
      const count = intParam(r.query, "count", 200, 1, 2000);
      const b = this.data.bars(c.chartId);
      b.chartId = c.chartId;
      b.period = this.control.periodOf(c.chartId, c.period);
      if (r.query.get("includeForming") === "false") {
        b.bars = b.bars.slice(0, -1);
        b.lastIsForming = false;
      }
      const before = r.query.get("before");
      if (before !== null) {
        const t = Date.parse(before);
        if (Number.isNaN(t) || !/(Z|[+-]\d{2}:\d{2})$/.test(before))
          throw new FakeHttpError(400, "INVALID_ARGUMENT", "'before' must be an ISO-8601 time with an offset.", false, { field: "before" });
        b.bars = b.bars.filter((row: any[]) => Date.parse(row[0]) < t);
        b.lastIsForming = false;
      }
      b.bars = b.bars.slice(-count);
      return b;
    });
    this.addRoute("GET /v1/charts/{chartId}/indicators/values", (r) => {
      const c = this.readyChart(r.params.chartId);
      const count = intParam(r.query, "count", 1, 1, 500);
      const v = this.data.indicatorValues(c.chartId);
      v.chartId = c.chartId;
      const ids = r.query.get("ids");
      if (ids) {
        const want = ids.split(",");
        for (const id of want)
          if (!v.indicators.some((i: any) => i.indicatorId === id))
            throw new FakeHttpError(404, "INDICATOR_NOT_FOUND", `No indicator ${id} on ${c.chartId}.`, false, { indicatorId: id });
        v.indicators = v.indicators.filter((i: any) => want.includes(i.indicatorId));
      }
      v.times = v.times.slice(-count);
      for (const i of v.indicators) for (const p of i.plots) p.values = p.values.slice(-count);
      return v;
    });
    this.addRoute("GET /v1/charts/{chartId}/screenshot", (r) => {
      const c = this.readyChart(r.params.chartId);
      intParam(r.query, "maxWidth", 1600, 400, 2400, "INVALID_ARGUMENT");
      const s = golden("screenshot");
      s.chartId = c.chartId;
      return s;
    });
    this.addRoute("GET /v1/bars", (r) => {
      const instrument = r.query.get("instrument");
      if (!instrument) throw new FakeHttpError(400, "INVALID_ARGUMENT", "instrument is required.", false, { field: "instrument" });
      const period = parsePeriodText(r.query.get("period"));
      const b = this.data.barsRequest(instrument, period);
      if (!b) throw new FakeHttpError(404, "INSTRUMENT_NOT_FOUND", `No instrument ${instrument}.`, false, { instrument });
      const count = intParam(r.query, "count", 200, 1, 2000);
      b.bars = b.bars.slice(-count);
      return b;
    });
    this.addRoute("GET /v1/instruments/{fullName}", (r) => {
      const i = this.data.instrument(r.params.fullName);
      if (i === undefined) throw new FakeHttpError(404, "INSTRUMENT_NOT_FOUND", `No instrument ${r.params.fullName}.`, false, { instrument: r.params.fullName });
      return i;
    });
    this.addRoute("GET /v1/accounts", () => this.data.accounts());
    this.addRoute("GET /v1/positions", (r) => {
      const a = this.account(r.query);
      const p = this.data.positions();
      if (a !== null) p.positions = p.positions.filter((x: any) => x.account === a);
      return p;
    });
    this.addRoute("GET /v1/orders", (r) => {
      const a = this.account(r.query);
      const state = r.query.get("state") ?? "working";
      if (state !== "working" && state !== "all")
        throw new FakeHttpError(400, "INVALID_ARGUMENT", "state must be 'working' or 'all'.", false, { field: "state" });
      const o = this.data.orders();
      if (a !== null) o.orders = o.orders.filter((x: any) => x.account === a);
      return o;
    });
    this.addRoute("GET /v1/risk", (r) => {
      const a = this.account(r.query);
      const k = this.data.risk();
      if (a !== null) k.risk = k.risk.filter((x: any) => x.account === a);
      return k;
    });
    this.addRoute("GET /v1/events", async (r) => {
      const waitMs = intParam(r.query, "waitMs", 0, 0, 25000, "INVALID_ARGUMENT");
      const afterRaw = r.query.get("after");
      const after = afterRaw === null ? undefined : Number(afterRaw);
      if (after !== undefined && !Number.isInteger(after))
        throw new FakeHttpError(400, "INVALID_ARGUMENT", "after must be an integer.", false, { field: "after" });
      const typesRaw = r.query.get("types");
      const types = typesRaw ? typesRaw.split(",") : undefined;
      for (const t of types ?? [])
        if (!(EVENT_TYPES as readonly string[]).includes(t))
          throw new FakeHttpError(400, "INVALID_ARGUMENT", `Unknown event type ${t}.`, false, { field: "types" });
      return this.state.query(after, types, waitMs);
    });
  }
}

function defaultDir(): string {
  const env = process.env.NT8BRIDGE_DIR;
  if (env && env.trim() !== "") return env;
  return join(process.env.LOCALAPPDATA ?? "", "NT8AgentBridge");
}
