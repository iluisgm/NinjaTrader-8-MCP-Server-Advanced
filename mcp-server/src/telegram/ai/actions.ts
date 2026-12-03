import { createHash, randomBytes } from "node:crypto";
import { z } from "zod";
import { ACTIONS, Account, ArmInput, CancelInput, ChartId, checkEnter, CloseInput, EnterInput, EXECUTION_TOOL_NAMES, FlattenInput, Instrument, MoveStopInput, MoveStopTo,
  PlanId, Qty, RejectInput, ScaleInInput, ScaleOutInput, Side, StopSpec } from "../../schemas/trade.js";
import type { AiTool } from "./claude.js";

/** What the phone may propose: the nine execution tools plus the three plan/agent switches. Nothing else, ever. */
export const PHONE_ACTIONS = Object.freeze(["arm_plan", "reject_draft", "enter_position", "scale_in_position", "scale_out_position", "close_position", "flatten_account",
  "cancel_order", "move_stop", "disarm_plan", "disarm_all_plans", "pause_agent"] as const);
export type PhoneAction = typeof PHONE_ACTIONS[number];
export const isPhoneAction = (name: string): name is PhoneAction => (PHONE_ACTIONS as readonly string[]).includes(name);
export const TRADE_LIMITS = Object.freeze({ maxActions: 3, maxArgBytes: 2048, proposalsPer10Min: 10, ttlCapSec: 30, summaryMaxChars: 3500, executorTimeoutMs: 45000,
  reconcileTimeoutMs: 15000, closeWaitMs: 20000, quoteMax: 300 });

const Alias = Account; // what the model sees: "ACCT-1"
/** What the model may send. Strict and explicit per tool: the host fills every safety field (account, expectedPosition, revision, hash, requestId) from its own fresh reads. */
export const PROPOSAL_SCHEMAS: Record<PhoneAction, z.ZodType<any>> = {
  arm_plan: z.strictObject({ planId: PlanId }),
  reject_draft: RejectInput,
  enter_position: z.strictObject({ account: Alias, instrument: Instrument, hostChartId: ChartId, side: Side, qty: Qty.optional(), riskUsd: z.number().positive().optional(), stop: StopSpec, maxRiskUsd: z.number().positive().optional() }),
  scale_in_position: z.strictObject({ account: Alias.optional(), instrument: Instrument, qty: Qty }),
  scale_out_position: z.strictObject({ account: Alias.optional(), instrument: Instrument, qty: Qty }),
  close_position: z.strictObject({ account: Alias.optional(), instrument: Instrument, qty: Qty.optional() }),
  flatten_account: z.strictObject({ account: Alias, instruments: z.array(Instrument).min(1).optional() }),
  cancel_order: z.strictObject({ orderId: z.string().min(1).max(64) }),
  move_stop: z.strictObject({ account: Alias.optional(), instrument: Instrument, to: MoveStopTo, allowLoosen: z.boolean().optional(), createIfMissing: z.boolean().optional() }),
  disarm_plan: z.strictObject({ planId: PlanId }),
  disarm_all_plans: z.strictObject({}),
  pause_agent: z.strictObject({}),
};
const compact = (value: unknown): any => {
  if (Array.isArray(value)) return value.map(compact);
  if (!value || typeof value !== "object") return value;
  return Object.fromEntries(Object.entries(value).filter(([key]) => !["$schema", "description", "title", "examples", "default"].includes(key)).map(([key, v]) => [key, compact(v)]));
};
/** The action menu shown to the model next to the read tools: names and argument shapes only. */
export const actionCatalog = (): AiTool[] => PHONE_ACTIONS.map((name) => ({ name, description: "", inputSchema: compact(z.toJSONSchema(PROPOSAL_SCHEMAS[name])) }));

/** One proposed action as the model wrote it. */
export interface Proposed { name: string; arguments: Record<string, unknown>; ownerQuote: string }
/** What the host knows from its own fresh reads when it checks a proposal. */
export interface Facts {
  accounts: Array<{ name: string; alias: string; kind: string }>;
  positions: Array<{ account: string; instrument: string; side: "long" | "short"; qty: number }>;
  orders: Array<{ orderId: string; account: string; instrument: string; name?: string; type?: string; state: string; stopPrice?: number }>;
  plans: Array<{ planId: string; state: string; account: string; name: string; revision: number; hash: string }>;
  charts: Array<{ chartId: string; instrument: string }>;
}
export interface FrozenAction { readonly tool: PhoneAction; readonly body: Readonly<Record<string, unknown>>; readonly requestId?: string; readonly summary: string; readonly line: string; readonly quote: string }
export type Prepared = { ok: true; action: FrozenAction } | { ok: false; reason: string };

export const normalize = (s: string): string => s.normalize("NFKD").replace(/\p{M}/gu, "").toLowerCase().replace(/\s+/g, " ").trim();
const LEXICON: Record<PhoneAction, readonly string[]> = {
  enter_position: ["buy", "sell", "long", "short", "enter", "go long", "go short", "compra", "comprar", "vende", "vender", "entra", "entrar"],
  scale_in_position: ["add", "scale in", "agrega", "agregar", "anade", "anadir", "suma"],
  scale_out_position: ["cover", "trim", "take off", "scale out", "reduce", "quita", "quitar", "reducir"],
  close_position: ["close", "exit", "get out", "cierra", "cerrar", "sal", "salir"],
  flatten_account: ["flatten", "close everything", "close all", "all out", "cierra todo", "cerrar todo"],
  cancel_order: ["cancel", "cancela", "cancelar"],
  move_stop: ["move", "stop", "breakeven", "break even", "trail", "tighten", "loosen", "widen", "mueve", "mover", "sube", "baja"],
  arm_plan: ["arm", "approve", "activate", "arma", "armar", "aprueba", "aprobar", "activa"],
  reject_draft: ["reject", "rechaza", "rechazar"],
  disarm_plan: ["disarm", "desarma", "desarmar"],
  disarm_all_plans: ["disarm all", "disarm everything", "desarma todo", "desarmar todo"],
  pause_agent: ["pause", "pausa", "pausar", "stop the agent"],
};
const word = (text: string, term: string): boolean => new RegExp(`(^|[^a-z0-9])${term.replace(/[.*+?^${}()|[\]\\]/g, "\\$&")}([^a-z0-9]|$)`).test(text);
const hasAny = (text: string, terms: readonly string[]): boolean => terms.some((t) => word(text, t));
const NUMBER_WORDS: Record<string, number> = { one: 1, two: 2, three: 3, four: 4, five: 5, six: 6, seven: 7, eight: 8, nine: 9, ten: 10, uno: 1, una: 1, dos: 2, tres: 3, cuatro: 4, cinco: 5, seis: 6, siete: 7, ocho: 8, nueve: 9, diez: 10 };
/** Every number the owner typed (digits, a comma read as a decimal point, and the words one to ten). */
export function numbersIn(normalized: string): Set<number> {
  const out = new Set<number>();
  for (const m of normalized.matchAll(/\d+(?:[.,]\d+)?/g)) out.add(Number(m[0].replace(",", ".")));
  for (const w of normalized.split(/[^a-z]+/)) if (w in NUMBER_WORDS) out.add(NUMBER_WORDS[w]);
  return out;
}
export const mintRequestId = (index: number): string => `tgai-${randomBytes(8).toString("hex")}-${index}`;
export function deepFreeze<T>(value: T): T {
  if (value && typeof value === "object" && !Object.isFrozen(value)) { Object.freeze(value); for (const v of Object.values(value)) deepFreeze(v); }
  return value;
}
export const bodyHash = (actions: readonly FrozenAction[]): string => createHash("sha256").update(JSON.stringify(actions.map((a) => [a.tool, a.body]))).digest("hex");

const last4 = (name: string): string => name.slice(-4);
const isWorking = (state: string): boolean => /^(working|accepted|submitted|partfilled|triggerpending|changepending|changesubmitted)$/i.test(state);
const isStop = (type?: string): boolean => /stop/i.test(type ?? "");
const WIDEN = ["loosen", "widen", "give it room", "afloja", "amplia"], CREATE = ["add", "place", "set", "put", "create", "pon", "coloca", "crea"];

interface Context { facts: Facts; ownerText: string; index: number; showAccount: boolean }
const refuse = (reason: string): Prepared => ({ ok: false, reason });

/** Account the owner named: the alias, its last four characters, its full name, or sim/live when that kind is unique. */
function accountNamed(n: string, facts: Facts, account: Facts["accounts"][number]): boolean {
  const tail = normalize(last4(account.name));
  if (word(n, normalize(account.alias)) || word(n, normalize(account.name)) || tail.length >= 3 && word(n, tail)) return true;
  return ["sim", "live"].includes(account.kind) && facts.accounts.filter((a) => a.kind === account.kind).length === 1 && word(n, account.kind);
}
function resolveAccount(given: string | undefined, instrument: string | undefined, c: Context, n: string, mustName: boolean): { account: Facts["accounts"][number] } | { reason: string } {
  const { facts } = c;
  let account = given === undefined ? undefined : facts.accounts.find((a) => a.alias.toLowerCase() === given.toLowerCase() || c.showAccount && a.name === given);
  if (given !== undefined && !account) return { reason: "That account is not one of yours." };
  if (!account) { // no account from the model: the one the owner named, if exactly one
    const named = facts.accounts.filter((a) => accountNamed(n, facts, a));
    if (named.length === 1) account = named[0];
  }
  if (!account && instrument) {
    const holders = [...new Set(facts.positions.filter((p) => p.instrument === instrument).map((p) => p.account))];
    if (holders.length === 1) account = facts.accounts.find((a) => a.name === holders[0]);
    else if (holders.length === 0) return { reason: `No open ${instrument} position.` };
  }
  if (!account && facts.accounts.length === 1) account = facts.accounts[0];
  if (!account) return { reason: "Name the account (for example its alias, its last four characters, or sim/live)." };
  const holders = instrument ? new Set(facts.positions.filter((p) => p.instrument === instrument).map((p) => p.account)).size : 0;
  if ((mustName || holders > 1) && facts.accounts.length > 1 && !accountNamed(n, facts, account)) return { reason: "Name the account in your message (its alias, last four characters, or sim/live)." };
  return { account };
}
const accountLabel = (a: Facts["accounts"][number]): string => `${a.alias}${a.name.length > 4 ? ` …${last4(a.name)}` : ""} (${a.kind === "sim" ? "SIM" : a.kind === "live" ? "LIVE" : "kind unknown"})`;
const rootOf = (instrument: string): string => normalize(instrument.split(" ")[0]);

/** Validate one proposal mechanically, fill the host-owned fields from fresh reads and write the summary the owner will tap on. The model's own wording is never shown. */
export function prepare(p: Proposed, c: Context): Prepared {
  if (!isPhoneAction(p.name)) return refuse("That action is not available from the phone.");
  const tool = p.name;
  if (Buffer.byteLength(JSON.stringify(p.arguments)) > TRADE_LIMITS.maxArgBytes) return refuse("The proposal is too large.");
  const N = normalize(c.ownerText), quote = normalize(p.ownerQuote);
  if (p.ownerQuote.length > TRADE_LIMITS.quoteMax || quote.length < 2 || !N.includes(quote)) return refuse("I could not match the action to your own words. Say it again, naming the action.");
  if (!hasAny(quote, LEXICON[tool])) return refuse("Your words do not name that action. Say what to do, for example \"close MNQ\".");
  const nums = numbersIn(N), has = (x: number | undefined): boolean => x === undefined || nums.has(x);
  const parsed = PROPOSAL_SCHEMAS[tool].safeParse(p.arguments);
  if (!parsed.success) {
    if (tool === "enter_position" && p.arguments.stop === undefined) return refuse("Name a stop (a price, ticks or dollars).");
    return refuse("The proposal's arguments are not valid.");
  }
  const a: any = parsed.data, { facts } = c;
  const requestId = (ACTIONS as readonly string[]).includes(tool) ? mintRequestId(c.index) : undefined;
  const done = (body: Record<string, unknown>, line: string): Prepared => ({ ok: true, action: deepFreeze({ tool, body, requestId, line, quote: p.ownerQuote.trim(), summary: line }) as FrozenAction });
  const rootNamed = (instrument: string): boolean => word(N, rootOf(instrument));
  const position = (account: string, instrument: string) => facts.positions.find((x) => x.account === account && x.instrument === instrument);
  const stops = (account: string, instrument: string) => facts.orders.filter((o) => o.account === account && o.instrument === instrument && isWorking(o.state) && isStop(o.type));
  const instrumentOk = (instrument: string): string | undefined => {
    if (rootNamed(instrument)) return undefined;
    return facts.positions.length === 1 && facts.positions[0].instrument === instrument ? undefined : "Name the instrument in your message.";
  };

  switch (tool) {
    case "enter_position": {
      if (a.stop.type === "rule") return refuse("Rule stops are not available from the phone; name a price, ticks or dollars.");
      if (!rootNamed(a.instrument)) return refuse("Name the instrument in your message.");
      if (!hasAny(N, a.side === "long" ? ["buy", "long", "go long", "compra", "comprar"] : ["sell", "short", "go short", "vende", "vender"])) return refuse("The side you named does not match.");
      if (!has(a.qty) || !has(a.riskUsd) || !has(a.maxRiskUsd) || !has(a.stop.price) || !has(a.stop.ticks) || !has(a.stop.usd)) return refuse("Every size, stop and price must be a number you typed.");
      const acct = resolveAccount(a.account, undefined, c, N, true); if ("reason" in acct) return refuse(acct.reason);
      const chart = facts.charts.find((x) => x.chartId === a.hostChartId);
      if (!chart || chart.instrument !== a.instrument) return refuse(`Chart ${a.hostChartId} does not show ${a.instrument}.`);
      const body = { requestId, account: acct.account.name, instrument: a.instrument, hostChartId: a.hostChartId, side: a.side, ...(a.qty !== undefined ? { qty: a.qty } : {}),
        ...(a.riskUsd !== undefined ? { riskUsd: a.riskUsd } : {}), stop: a.stop, ...(a.maxRiskUsd !== undefined ? { maxRiskUsd: a.maxRiskUsd } : {}) };
      const full = EnterInput.safeParse(body); if (!full.success) return refuse("The proposal's arguments are not valid.");
      const problem = checkEnter(full.data); if (problem) return refuse(problem.message);
      const stop = a.stop.type === "price" ? `@ ${a.stop.price}` : a.stop.type === "ticks" ? `${a.stop.ticks} ticks` : `$${a.stop.usd}`;
      const size = a.qty !== undefined ? `${a.side === "long" ? "BUY" : "SELL"} ${a.qty} ${a.instrument} at market now` : `${a.side === "long" ? "BUY" : "SELL"} ${a.instrument} sized by risk $${a.riskUsd}${a.maxRiskUsd !== undefined ? ` · max risk $${a.maxRiskUsd}` : ""} at market now`;
      return done(full.data as any, `${size}\nStop: ${stop}${a.stop.type === "usd" ? (a.qty !== undefined ? " (whole position)" : " per contract distance") : ""} · Chart ${a.hostChartId}\nAccount: ${accountLabel(acct.account)}`);
    }
    case "scale_in_position": case "scale_out_position": case "close_position": case "move_stop": {
      const instrumentProblem = instrumentOk(a.instrument); if (instrumentProblem) return refuse(instrumentProblem);
      const acct = resolveAccount(a.account, a.instrument, c, N, false); if ("reason" in acct) return refuse(acct.reason);
      const pos = position(acct.account.name, a.instrument); if (!pos) return refuse(`No open ${a.instrument} position on that account.`);
      if (!has(a.qty)) return refuse("Every quantity must be a number you typed.");
      const label = accountLabel(acct.account), held = `${a.instrument} ${pos.side} ${pos.qty}`, expectedPosition = { side: pos.side, qty: pos.qty };
      if (tool === "close_position") {
        const body = CloseInput.safeParse({ requestId, account: acct.account.name, instrument: a.instrument, ...(a.qty !== undefined ? { qty: a.qty } : {}), expectedPosition }); if (!body.success) return refuse("The proposal's arguments are not valid.");
        return done(body.data, `${a.qty !== undefined ? `CLOSE ${a.qty} of` : "CLOSE ALL"} ${held} at market${a.qty === undefined ? ` (also cancels every working ${a.instrument} order)` : ""}\nAccount: ${label}`);
      }
      if (tool === "scale_out_position") {
        const body = ScaleOutInput.safeParse({ requestId, account: acct.account.name, instrument: a.instrument, qty: a.qty, expectedPosition }); if (!body.success) return refuse("The proposal's arguments are not valid.");
        return done(body.data, `TAKE OFF ${a.qty} of ${held}\nAccount: ${label}`);
      }
      const working = stops(acct.account.name, a.instrument);
      if (tool === "scale_in_position") {
        if (working.length !== 1 || !(Number(working[0].stopPrice) > 0)) return refuse("I need exactly one working protective stop on that position to add to it.");
        const body = ScaleInInput.safeParse({ requestId, account: acct.account.name, instrument: a.instrument, qty: a.qty, expectedPosition, expectedStopPrice: working[0].stopPrice }); if (!body.success) return refuse("The proposal's arguments are not valid.");
        return done(body.data, `ADD ${a.qty} to ${held} · stop @ ${working[0].stopPrice} grows to the whole position\nAccount: ${label}`);
      }
      // move_stop
      const to = a.to as { price?: number; breakeven?: true; offsetTicks?: number };
      if (to.price !== undefined && !has(to.price)) return refuse("The new stop price must be a number you typed.");
      if (to.breakeven && !hasAny(N, ["breakeven", "break even", "be"])) return refuse("Say \"breakeven\" to move the stop to breakeven.");
      if (to.offsetTicks !== undefined && !has(to.offsetTicks)) return refuse("The breakeven offset must be a number you typed.");
      if (a.allowLoosen === true && !hasAny(N, WIDEN)) return refuse("Say \"loosen\" or \"widen\" to move a stop away from price.");
      if (a.createIfMissing === true && !(word(N, "stop") && hasAny(N, CREATE))) return refuse("Say \"place a stop\" to create a missing stop.");
      if (working.length > 1) return refuse("There is more than one working stop on that position; move it in NinjaTrader.");
      if (working.length === 0 && a.createIfMissing !== true) return refuse("There is no working stop to move. Say \"place a stop at <price>\" to create one.");
      const body = MoveStopInput.safeParse({ requestId, account: acct.account.name, instrument: a.instrument, expectedPosition, to, ...(working.length === 1 ? { expectedStopPrice: working[0].stopPrice } : {}),
        ...(a.allowLoosen !== undefined ? { allowLoosen: a.allowLoosen } : {}), ...(a.createIfMissing !== undefined ? { createIfMissing: a.createIfMissing } : {}) });
      if (!body.success) return refuse("The proposal's arguments are not valid.");
      const target = to.breakeven ? `breakeven +${to.offsetTicks ?? 0} ticks` : `${to.price}`;
      return done(body.data, `MOVE STOP ${held} → ${target}${working.length === 1 ? ` (now ${working[0].stopPrice})` : ""}${a.allowLoosen ? " · LOOSEN allowed" : ""}${a.createIfMissing ? " · creates a stop if none" : ""}\nAccount: ${label}`);
    }
    case "flatten_account": {
      const acct = resolveAccount(a.account, undefined, c, N, true); if ("reason" in acct) return refuse(acct.reason);
      for (const instrument of a.instruments ?? []) if (!rootNamed(instrument)) return refuse("Name each instrument in your message.");
      const body = FlattenInput.safeParse({ requestId, account: acct.account.name, ...(a.instruments ? { instruments: a.instruments } : {}) }); if (!body.success) return refuse("The proposal's arguments are not valid.");
      return done(body.data, `FLATTEN account ${accountLabel(acct.account)} — ${a.instruments ? `only ${a.instruments.join(", ")}` : "every position closed, every working order cancelled, its armed/held plans disarmed"}`);
    }
    case "cancel_order": {
      const order = facts.orders.find((o) => o.orderId === a.orderId);
      if (!order) return refuse("That order was not found.");
      if (!isWorking(order.state)) return refuse("That order is not working.");
      if (!word(N, normalize(a.orderId))) {
        const candidates = facts.orders.filter((o) => isWorking(o.state) && rootNamed(o.instrument));
        if (!(candidates.length === 1 && candidates[0].orderId === a.orderId)) return refuse("Name the order id, or the instrument when only one order is working.");
      }
      const acct = facts.accounts.find((x) => x.name === order.account); if (!acct) return refuse("That order's account is not one of yours.");
      const body = CancelInput.safeParse({ requestId, account: order.account, orderId: order.orderId, ...(order.name ? { expectName: order.name } : {}) }); if (!body.success) return refuse("The proposal's arguments are not valid.");
      return done(body.data, `CANCEL order ${order.orderId}${order.name ? ` "${order.name}"` : ""} ${order.instrument} (may leave a position unprotected)\nAccount: ${accountLabel(acct)}`);
    }
    case "arm_plan": case "reject_draft": case "disarm_plan": {
      const plan = facts.plans.find((x) => x.planId === a.planId);
      if (!plan) return refuse("That plan was not found.");
      const eligible = (s: string): boolean => tool === "arm_plan" ? ["draft", "held"].includes(s) : tool === "reject_draft" ? s === "draft" : ["armed", "held"].includes(s);
      if (!eligible(plan.state)) return refuse(`Plan ${plan.planId} is ${plan.state}; it cannot be ${tool === "arm_plan" ? "armed" : tool === "reject_draft" ? "rejected" : "disarmed"} now.`);
      if (!word(N, a.planId) && facts.plans.filter((x) => eligible(x.state)).length !== 1) return refuse("Name the plan id (for example p_0001).");
      if (tool === "arm_plan") {
        const body = ArmInput.safeParse({ requestId, account: plan.account, planId: plan.planId, revision: plan.revision, hash: plan.hash }); if (!body.success) return refuse("The plan is not in a state the host can arm.");
        return done(body.data, `ARM plan ${plan.planId} "${plan.name}" rev ${plan.revision} (it can enter by itself when it triggers)`);
      }
      return done({ planId: plan.planId }, tool === "reject_draft" ? `REJECT draft ${plan.planId} "${plan.name}"` : `DISARM plan ${plan.planId} "${plan.name}" (does not cancel orders or close positions)`);
    }
    case "disarm_all_plans": return done({}, "DISARM ALL plans on EVERY account (Plans OFF until you switch it on in NinjaTrader)");
    case "pause_agent": return done({}, "PAUSE AGENT (Agent OFF, all plans disarmed; Telegram goes quiet until you switch Agent ON in NinjaTrader)");
  }
}
/** pause_agent and disarm_all_plans end the bundle: nothing after them can run on a paused agent. */
export const mustBeLast = (tool: string): boolean => tool === "pause_agent" || tool === "disarm_all_plans";

/** The confirm text: host-written only, one chunk. */
export function confirmText(actions: readonly FrozenAction[], quote: string, ttlSec: number): string {
  const head = actions.length === 1 ? `CONFIRM? ${actions[0].summary}` : `CONFIRM? ${actions.length} actions, in this order; stops at the first that does not complete:\n${actions.map((a, i) => `${i + 1}) ${a.summary}`).join("\n")}`;
  const ids = actions.map((a) => a.requestId).filter(Boolean).join(", ");
  return `${head}\nYou said: "${quote}"\n${ids ? `Request ${ids} · ` : ""}expires in ${ttlSec} s · one tap, once\nEvery phone action needs this tap (Ultra is not used). Sent is not filled.`;
}

export type OutcomeClass = "completed" | "sent" | "refused" | "rejected" | "unknown";
const PLAIN: Record<string, string> = { AGENT_PAUSED: "Agent is OFF", PLANS_OFF: "Plans switch is OFF", ORDERS_DRY: "Plan orders is DRY RUN", QTY_ABOVE_CEILING: "above your contract ceiling", DAILY_LOSS_LIMIT: "daily-loss guard",
  POSITION_MISMATCH: "position changed since it was read", REQUEST_ID_REUSED: "a different action already used this request id", REVISION_MISMATCH: "plan changed", NO_POSITION: "no such position", MANAGER_BUSY: "busy, try again",
  ACCOUNT_NOT_FOUND: "unknown account", ACCOUNT_NOT_CONNECTED: "account not connected", ACCOUNT_MISMATCH: "account mismatch", PLAN_NOT_EDITABLE: "plan not editable", ORDER_NOT_WORKING: "order not working",
  ENTRY_REJECTED: "entry rejected", INVALID_ARGUMENT: "invalid argument" };
const plain = (code: string): string => PLAIN[code] ?? (/^STOP_/.test(code) ? "stop problem" : "see NinjaTrader");
export interface Outcome { class: OutcomeClass; code: string; replayed: boolean; state: string; filledQty?: number; avgPrice?: number; stopPrice?: number; sent?: string; warnings: string[] }
const CODE = /^([A-Z][A-Z0-9_]{1,63}):/;
/** Reads the executor's MCP result. Only machine fields are used; free text from the bridge never reaches Telegram. */
export function classify(tool: PhoneAction, res: { content?: any[]; isError?: boolean } | undefined): Outcome {
  const base: Outcome = { class: "unknown", code: "", replayed: false, state: "", warnings: [] };
  const text = res?.content?.find((c) => c?.type === "text" && typeof c.text === "string")?.text as string | undefined;
  if (!res || text === undefined) return base;
  let data: any; try { data = JSON.parse(text); } catch { /* an error line, not JSON */ }
  if (data && typeof data === "object" && typeof data.state === "string") {
    const out: Outcome = { ...base, state: data.state, replayed: data.replayed === true, sent: typeof data.sent === "string" ? data.sent : undefined,
      filledQty: Number.isFinite(data.fill?.filledQty) ? data.fill.filledQty : undefined, avgPrice: Number.isFinite(data.fill?.avgPrice) ? data.fill.avgPrice : undefined, stopPrice: Number.isFinite(data.stop?.price) ? data.stop.price : undefined,
      warnings: Array.isArray(data.warnings) ? data.warnings.filter((w: unknown) => typeof w === "string" && /^[A-Z][A-Z0-9_]{1,63}$/.test(w)).slice(0, 5) : [] };
    if (data.state === "completed") return { ...out, class: "completed" };
    if (["requested", "accepted", "pending"].includes(data.state)) return { ...out, class: "sent" };
    if (data.state === "rejected") return { ...out, class: "rejected", code: typeof data.reason?.code === "string" && /^[A-Z][A-Z0-9_]{1,63}$/.test(data.reason.code) ? data.reason.code : "" };
    return { ...out, class: "unknown" };
  }
  if (!res.isError) return !(ACTIONS as readonly string[]).includes(tool) ? { ...base, class: "completed" } : base;
  const code = CODE.exec(text)?.[1] ?? "";
  if (["OUTCOME_UNKNOWN", "TIMEOUT", "BRIDGE_UNREACHABLE"].includes(code)) return { ...base, code };
  return code ? { ...base, class: "refused", code } : base;
}
export function outcomeLine(action: FrozenAction, o: Outcome): string {
  const first = action.line.split("\n")[0];
  if (o.class === "completed") {
    const fill = o.filledQty !== undefined ? ` · filled ${o.filledQty}${o.avgPrice !== undefined ? ` @ ${o.avgPrice}` : ""}` : "";
    return `${o.replayed ? "ALREADY DONE EARLIER (replayed) · " : "DONE · "}${first}${fill}${o.stopPrice !== undefined ? ` · stop ${o.stopPrice} working` : ""}${o.warnings.length ? ` · warnings ${o.warnings.join(",")}` : ""}`;
  }
  if (o.class === "sent") return `SENT, NOT CONFIRMED FILLED · ${first} · state ${o.state}. Check /positions and /orders. Not repeated.`;
  if (o.class === "refused" || o.class === "rejected") return `REFUSED by NinjaTrader · ${first} · ${o.code || "REFUSED"}: ${plain(o.code)}${o.sent === "maybe" ? ". It may have reached the broker; check /orders" : ""}`;
  return `STATE UNKNOWN · ${first} · not repeated. Check /positions and /orders now.`;
}
export const notSent = (action: FrozenAction, why: string): string => `NOT SENT · ${action.line.split("\n")[0]} · ${why}`;
void EXECUTION_TOOL_NAMES;
