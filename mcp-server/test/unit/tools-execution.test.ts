import { createServer as createNetServer } from "node:net";
import { afterEach, describe, expect, test } from "vitest";
import { BridgeError } from "../../src/bridge/errors.js";
import { executionTools, executeCall, isTransportFailure, OUTCOME_UNKNOWN_MESSAGE } from "../../src/tools/execution.js";
import type { ToolContext } from "../../src/tools/registry.js";
import { WAIT_BUDGET_MS, type ActionResult } from "../../src/schemas/trade.js";
import { writeSession } from "./helpers.js";
import { connected } from "./mcp.js";
import { flatWorld, defaultWorld, INSTRUMENT } from "./trade-helpers.js";

/** WP-B2 (DRAFT D-062 to D-069, spec §2): the execution tools over MCP against the fake bridge's world, and the reconcile rule against a stub client. */

type Conn = Awaited<ReturnType<typeof connected>>;
let c: Conn | undefined;
afterEach(async () => {
  await c?.close();
  c = undefined;
});

const tool = (name: string) => executionTools.find((t) => t.name === name)!;
const enterArgs = (over: Record<string, unknown> = {}) => ({ requestId: "tool-enter-0001", account: "Sim101", instrument: INSTRUMENT, hostChartId: "c1", side: "long", qty: 1, stop: { type: "ticks", ticks: 40 }, ...over });

describe("the tool contract", () => {
  test("requestId is required, supplied by the agent, and has the documented shape, on the eight tools that send; reject_draft has none", () => {
    for (const name of ["arm_plan", "enter_position", "scale_in_position", "scale_out_position", "close_position", "flatten_account", "cancel_order", "move_stop"]) {
      const s = tool(name).inputSchema;
      expect(Object.keys(s.shape), name).toContain("requestId");
      expect(s.safeParse({}).success).toBe(false);
    }
    expect(Object.keys(tool("reject_draft").inputSchema.shape)).toEqual(["planId"]);
    const rid = tool("move_stop").inputSchema.shape.requestId;
    for (const good of ["abcdefgh", "turn-12:move_stop.1", "A".repeat(64)]) expect(rid.safeParse(good).success, good).toBe(true);
    for (const bad of ["short", "has space 1", "a".repeat(65), "bad/slash1", ""]) expect(rid.safeParse(bad).success, bad).toBe(false);
  });

  test("account is required on every execution tool: the bridge never defaults it", () => {
    for (const name of ["arm_plan", "enter_position", "scale_in_position", "scale_out_position", "close_position", "flatten_account", "cancel_order", "move_stop"]) expect(Object.keys(tool(name).inputSchema.shape), name).toContain("account");
  });

  test("there is no ultra field and no way to say 'no stop' on enter_position", () => {
    const s = tool("enter_position").inputSchema;
    expect(Object.keys(s.shape)).not.toContain("ultra");
    expect(s.safeParse({ ...enterArgs(), ultra: true }).success).toBe(false);
    const { stop: _s, ...noStop } = enterArgs();
    expect(s.safeParse(noStop).success).toBe(false);
    for (const stop of [{ type: "none" }, { type: "default" }, {}, { type: "usd" }, { type: "ticks", ticks: 0 }]) expect(s.safeParse(enterArgs({ stop })).success, JSON.stringify(stop)).toBe(false);
  });

  test("a missing requestId is refused by the tool before anything is sent (an id is never generated for the agent)", async () => {
    c = await connected({ profile: "trader", bridge: { world: flatWorld() } });
    const { requestId: _r, ...noId } = enterArgs();
    const before = c.bridge.state.requestCount;
    const r = await c.call("enter_position", noId);
    expect(r.isError).toBe(true);
    expect(c.bridge.state.requestCount).toBe(before);
    expect(c.bridge.book.allOrders()).toHaveLength(0);
  });

  test("a bad stop rule is INVALID_ARGUMENT from the tool, in the plan checker's words, and nothing is sent; a good one is accepted", async () => {
    c = await connected({ profile: "trader", bridge: { world: flatWorld() } });
    await c.call("bridge_status"); // the server checks the API version on its first call
    const before = c.bridge.state.requestCount;
    const bad = await c.call("enter_position", enterArgs({ stop: { type: "rule", rule: { type: "bar_extreme", bar: { extreme_of_last: 0 }, extreme: "auto" } } }));
    expect(bad.text).toMatch(/^INVALID_ARGUMENT: .*stop rule is not valid/);
    expect(bad.text).toContain('"field":"stop.rule.');
    expect(c.bridge.state.requestCount).toBe(before);
    const both = await c.call("enter_position", enterArgs({ riskUsd: 50 }));
    expect(both.text).toMatch(/^INVALID_ARGUMENT: Send exactly one of qty or riskUsd/);
    const none = await c.call("enter_position", enterArgs({ qty: undefined }));
    expect(none.text).toMatch(/^INVALID_ARGUMENT: Send exactly one of qty or riskUsd\. No size from the trader: send qty = trade\.defaultQty\./);
    expect(c.bridge.state.requestCount).toBe(before);
    const good = await c.call("enter_position", enterArgs({ stop: { type: "rule", rule: { type: "bar_extreme", bar: { extreme_of_last: 5 }, extreme: "auto", offsetTicks: 10 } } }));
    expect(good.data).toMatchObject({ state: "completed", stop: { price: 19997.25 } });
  });
});

describe("over MCP against the fake world (trader profile)", () => {
  test("enter_position: completed is not an error; the answer is the ActionResult; the second identical call is a replay", async () => {
    c = await connected({ profile: "trader", bridge: { world: flatWorld() } });
    const r = await c.call("enter_position", enterArgs());
    expect(r.isError).toBe(false);
    expect(r.data).toMatchObject({ action: "enter_position", state: "completed", final: true, replayed: false, fill: { filledQty: 1 }, stop: { price: 19990, qty: 1 } });
    const again = await c.call("enter_position", enterArgs());
    expect(again.data).toMatchObject({ state: "completed", replayed: true, actionId: r.data.actionId });
    expect(c.bridge.book.allOrders()).toHaveLength(2);
  });

  test("a rejection after sending is isError true with the full ActionResult in the text; a refusal before sending is isError true with the code", async () => {
    c = await connected({ profile: "trader", bridge: { world: flatWorld((w) => (w.faults.rejectEntry = true)) } });
    const rej = await c.call("enter_position", enterArgs());
    expect(rej.isError).toBe(true);
    expect(JSON.parse(rej.text)).toMatchObject({ state: "rejected", final: true, sent: "yes", reason: { code: "ENTRY_REJECTED" } });
    const gate = await c.call("enter_position", enterArgs({ requestId: "tool-enter-0002", qty: 11 }));
    expect(gate.isError).toBe(true);
    expect(gate.text).toMatch(/^QTY_ABOVE_CEILING: The contract ceiling is 10 and this would make 11\. Nothing was sent\./);
    expect(gate.text).toContain('"ceiling":10');
  });

  test("pending and accepted are not errors, and say sent, not filled", async () => {
    c = await connected({ profile: "trader", bridge: { world: flatWorld((w) => (w.fills = { delayMs: 10000 })) } });
    const r = await c.call("enter_position", enterArgs());
    expect(r.isError).toBe(false);
    expect(r.data).toMatchObject({ state: "pending", final: false, sent: "yes", fill: { filledQty: 0 } });
    c.bridge.flushFills();
    const done = await c.call("get_action_result", { requestId: "tool-enter-0001" });
    expect(done.isError).toBe(false);
    expect(done.data).toMatchObject({ state: "completed", final: true });
    expect(done.raw.structuredContent).toMatchObject({ state: "completed", actionId: r.data.actionId });
  });

  test("the response is dropped after the action ran: the tool reconciles with the same id and reports the real state, once", async () => {
    c = await connected({ profile: "trader", bridge: { world: defaultWorld((w) => (w.faults.dropResponseAfterExecute = ["POST /v1/trade/close"])) } });
    const r = await c.call("close_position", { requestId: "tool-close-0001", account: "Sim101", instrument: INSTRUMENT, expectedPosition: { side: "long", qty: 2 } });
    expect(r.isError).toBe(false);
    expect(r.data).toMatchObject({ state: "completed", final: true, fill: { filledQty: 2 } });
    expect(c.bridge.book.allPositions().filter((p) => p.account === "Sim101")).toHaveLength(0);
    // one close order only: the tool read the result, it did not send the close a second time
    expect(c.bridge.book.allOrders().filter((o) => o.account === "Sim101" && o.name.endsWith(":X"))).toHaveLength(1);
  });

  test("a bridge restart between send and reply: the tool answers unknown BRIDGE_RESTARTED (isError), the action ran once, and a repeat does not run it again", async () => {
    c = await connected({ profile: "trader", bridge: { world: defaultWorld((w) => (w.faults.restartBetween = true)) } });
    const args = { requestId: "tool-trim-0001", account: "Sim101", instrument: INSTRUMENT, qty: 1, expectedPosition: { side: "long", qty: 2 } };
    const r = await c.call("scale_out_position", args);
    expect(r.isError).toBe(true);
    expect(JSON.parse(r.text)).toMatchObject({ state: "unknown", final: true, sent: "maybe", reason: { code: "BRIDGE_RESTARTED" } });
    expect(c.bridge.book.position("Sim101", INSTRUMENT)!.qty).toBe(1);
    const again = await c.call("scale_out_position", args);
    expect(JSON.parse(again.text)).toMatchObject({ state: "unknown", replayed: true });
    expect(c.bridge.book.position("Sim101", INSTRUMENT)!.qty).toBe(1);
  });

  test("arm_plan and reject_draft by their tools: draft, arm with the revision and hash, the plan says armed by the agent; a rejected draft is cancelled", async () => {
    c = await connected({ profile: "trader", bridge: { world: flatWorld() } });
    const plan = {
      name: "Long above the band",
      account: "Sim101",
      instrument: INSTRUMENT,
      hostChartId: "c1",
      intent: "entry",
      side: "long",
      expectedPosition: { side: "flat" },
      trigger: { condition: { close: "above", level: { indicator: "SampleBand", plot: "Upper" } } },
      entry: { type: "market" },
      stop: { type: "price", price: 19990, minTicks: 4 },
      sizing: { mode: "risk", riskUsd: 100 },
      maxRiskUsd: 100,
      maxQty: 5,
    };
    const d = (await c.call("draft_plan", { plan })).data.plan;
    const armed = await c.call("arm_plan", { requestId: "tool-arm-0001", account: "Sim101", planId: d.planId, revision: d.revision, hash: d.hash });
    expect(armed.isError).toBe(false);
    expect(armed.data).toMatchObject({ action: "arm_plan", state: "completed", refs: { planId: d.planId } });
    expect((await c.call("get_plan", { planId: d.planId })).data.plan).toMatchObject({ state: "armed", armedBy: "agent" });
    const stale = await c.call("arm_plan", { requestId: "tool-arm-0002", account: "Sim101", planId: d.planId, revision: 9, hash: d.hash });
    expect(stale.text).toMatch(/^PLAN_NOT_EDITABLE: /); // already armed
    const d2 = (await c.call("draft_plan", { plan: { ...plan, name: "second" } })).data.plan;
    const rej = await c.call("reject_draft", { planId: d2.planId });
    expect(rej.isError).toBe(false);
    expect(rej.data.plan).toMatchObject({ state: "cancelled", stateReason: "REJECTED_BY_AGENT" });
    expect((await c.call("reject_draft", { planId: d.planId })).text).toMatch(/^PLAN_NOT_EDITABLE: /);
  });

  test("move_stop, scale_in, cancel_order, flatten by their tools; the answers carry the facts the agent reports", async () => {
    c = await connected({ profile: "trader", bridge: { world: defaultWorld() } });
    const long2 = { side: "long", qty: 2 };
    const m = await c.call("move_stop", { requestId: "tool-move-0001", account: "Sim101", instrument: INSTRUMENT, expectedPosition: long2, to: { price: 19960 }, expectedStopPrice: 19950 });
    expect(m.data).toMatchObject({ state: "completed", before: { stopPrice: 19950 }, after: { stopPrice: 19960, direction: "tighten" } });
    const loosen = await c.call("move_stop", { requestId: "tool-move-0002", account: "Sim101", instrument: INSTRUMENT, expectedPosition: long2, to: { price: 19900 }, expectedStopPrice: 19960 });
    expect(loosen.text).toMatch(/^WOULD_LOOSEN_STOP: /);
    const s = await c.call("scale_in_position", { requestId: "tool-add-0001", account: "Sim101", instrument: INSTRUMENT, qty: 1, expectedPosition: long2, expectedStopPrice: 19960 });
    expect(s.data).toMatchObject({ state: "completed", stop: { qty: 3 } });
    const f = await c.call("flatten_account", { requestId: "tool-flat-0001", account: "Sim101" });
    expect(f.data).toMatchObject({ state: "completed", after: { positions: [{ instrument: INSTRUMENT, qty: 0 }] } });
    const x = await c.call("cancel_order", { requestId: "tool-canc-0001", account: "Sim101", orderId: "ord-0001" });
    expect(x.text).toMatch(/^ORDER_NOT_WORKING: /);
  });

  test("LIVE-TEST gets the same answers as Sim101 through the tools too", async () => {
    c = await connected({ profile: "trader", bridge: { world: defaultWorld() } });
    const a = await c.call("move_stop", { requestId: "tool-move-sim01", account: "Sim101", instrument: INSTRUMENT, expectedPosition: { side: "long", qty: 2 }, to: { price: 19960 }, expectedStopPrice: 19950 });
    const b = await c.call("move_stop", { requestId: "tool-move-liv01", account: "LIVE-TEST", instrument: INSTRUMENT, expectedPosition: { side: "long", qty: 2 }, to: { price: 19960 }, expectedStopPrice: 19950 });
    const norm = (d: any) => JSON.parse(JSON.stringify({ ...d, account: "A", requestId: "R", actionId: "T", refs: { ...d.refs, orderIds: [] }, stop: { ...d.stop, orderId: "O" } }));
    expect(norm(b.data)).toEqual(norm(a.data));
  });

  test("notices from the tool follow Kaze's rules: a valid one is shown, VWAP is refused (spelled out instead), 49 characters never reach the bridge", async () => {
    c = await connected({ profile: "trader", bridge: { world: flatWorld() } });
    expect((await c.call("send_notice", { text: "Price reached the average price." })).data.shown).toBe(true);
    expect((await c.call("send_notice", { text: "Price reached VWAP." })).text).toMatch(/^INVALID_ARGUMENT: .*text/);
    const before = c.bridge.state.requestCount;
    expect((await c.call("send_notice", { text: "x".repeat(49) })).isError).toBe(true);
    expect(c.bridge.state.requestCount).toBe(before);
    expect(c.bridge.book.allOrders()).toHaveLength(0);
  });
});

// ---------------------------------------------------------------- the reconcile rule, against a stub client

type Step = BridgeError | ActionResult | "never";
function stub(script: Array<{ method: string; path: RegExp; do: Step }>) {
  const calls: Array<{ method: string; path: string; timeoutMs: number | undefined; body: unknown }> = [];
  const client = {
    request: async (method: string, path: string, opts: { timeoutMs?: number; body?: unknown } = {}) => {
      calls.push({ method, path, timeoutMs: opts.timeoutMs, body: opts.body });
      const next = script.shift();
      if (!next) throw new Error(`unexpected call ${method} ${path}`);
      expect(method, path).toBe(next.method);
      expect(path).toMatch(next.path);
      if (next.do instanceof BridgeError) throw next.do;
      return next.do;
    },
  };
  return { ctx: { client } as unknown as ToolContext, calls, left: () => script.length };
}

const result = (state: ActionResult["state"], over: Partial<ActionResult> = {}): ActionResult => ({
  requestId: "stub-req-0001",
  actionId: "t_0001",
  action: "close_position",
  state,
  final: state !== "pending" && state !== "accepted" && state !== "requested",
  sent: "yes",
  replayed: false,
  account: "Sim101",
  instrument: INSTRUMENT,
  refs: { planId: null, orderIds: [] },
  fill: null,
  stop: null,
  before: null,
  after: null,
  reason: null,
  warnings: [],
  observedAt: "2026-01-05T09:30:00.000-05:00",
  ...over,
});
const lost = () => new BridgeError("BRIDGE_UNREACHABLE", "x", false, { connection: "lost" });
const timeout = () => new BridgeError("TIMEOUT", "x", true);
const call = { tool: "close_position", action: "close_position" as const, method: "POST" as const, path: "/v1/trade/close", body: { requestId: "stub-req-0001" }, requestId: "stub-req-0001" };

describe("the real client and a closed NinjaTrader", () => {
  /** A port nobody listens on: bind to 0, read the number, close. */
  const closedPort = (): Promise<number> =>
    new Promise((resolve) => {
      const srv = createNetServer();
      srv.listen(0, "127.0.0.1", () => {
        const port = (srv.address() as { port: number }).port;
        srv.close(() => resolve(port));
      });
    });

  test("a refused connection is BRIDGE_UNREACHABLE with no details.connection, after exactly one attempt: nothing was sent, so never OUTCOME_UNKNOWN", async () => {
    c = await connected({ profile: "trader", startBridge: false });
    writeSession(process.env.NT8BRIDGE_DIR!, await closedPort(), "a-test-token");
    const r = await c.call("close_position", { requestId: "tool-close-down1", account: "Sim101", instrument: INSTRUMENT, expectedPosition: { side: "long", qty: 2 } });
    expect(r.isError).toBe(true);
    expect(r.text).toMatch(/^BRIDGE_UNREACHABLE: /);
    expect(r.text).not.toContain("connection");
    expect(r.text).not.toContain("OUTCOME_UNKNOWN");
    const flat = await c.call("flatten_account", { requestId: "tool-flat-down1", account: "Sim101" });
    expect(flat.text).toMatch(/^BRIDGE_UNREACHABLE: /);
    expect(flat.text).not.toContain("OUTCOME_UNKNOWN");
  });

  test("the client tags a refused connection plainly and a dropped one as lost", async () => {
    const { BridgeClient } = await import("../../src/bridge/client.js");
    c = await connected({ profile: "trader", startBridge: false });
    writeSession(process.env.NT8BRIDGE_DIR!, await closedPort(), "a-test-token");
    const err = await new BridgeClient().request("POST", "/v1/trade/close", { body: {} }).catch((e) => e);
    expect(err).toBeInstanceOf(BridgeError);
    expect(err.code).toBe("BRIDGE_UNREACHABLE");
    expect(err.details).toBeUndefined();
    expect(isTransportFailure(err)).toBe(false);
  });
});

describe("a connection that drops after it was made (real sockets)", () => {
  test("the client tags it lost; the tool reads the result once, finds the bridge still silent, and answers OUTCOME_UNKNOWN, never a second POST", async () => {
    const requests: string[] = [];
    const srv = createNetServer((sock) => {
      sock.on("error", () => {});
      sock.once("data", (d) => {
        requests.push(d.toString("utf8").split(/\r?\n/)[0].replace(/ HTTP\/1\.1$/, ""));
        sock.destroy(); // read the request, close without an answer
      });
    });
    const port: number = await new Promise((resolve) => srv.listen(0, "127.0.0.1", () => resolve((srv.address() as { port: number }).port)));
    try {
      c = await connected({ profile: "trader", startBridge: false });
      writeSession(process.env.NT8BRIDGE_DIR!, port, "a-test-token");
      const r = await c.call("close_position", { requestId: "tool-close-drop1", account: "Sim101", instrument: INSTRUMENT, expectedPosition: { side: "long", qty: 2 } });
      expect(r.isError).toBe(true);
      expect(r.text).toMatch(/^OUTCOME_UNKNOWN: State unknown\. Do not send it again with a new id\. Read positions and orders, then say what you found\./);
      expect(r.text).toContain("tool-close-drop1");
      // the server's own version check first, then the POST, then ONE read of the result by the same id: no second POST
      expect(requests).toEqual(["GET /v1/status", "POST /v1/trade/close", "GET /v1/trade/results/tool-close-drop1"]);
      const { BridgeClient } = await import("../../src/bridge/client.js");
      const err = await new BridgeClient().request("GET", "/v1/status").catch((e) => e);
      expect(err.code).toBe("BRIDGE_UNREACHABLE");
      expect(err.details).toEqual({ connection: "lost" });
    } finally {
      srv.closeAllConnections?.();
      await new Promise<void>((resolve) => srv.close(() => resolve()));
    }
  });
});

describe("the reconcile rule (spec §2.1)", () => {
  test("which failures count as transport failures: a timeout, a connection lost after it was made; not a refusal to connect, not an error envelope", () => {
    expect(isTransportFailure(timeout())).toBe(true);
    expect(isTransportFailure(lost())).toBe(true);
    expect(isTransportFailure(new BridgeError("BRIDGE_UNREACHABLE", "refused", false))).toBe(false);
    expect(isTransportFailure(new BridgeError("QTY_ABOVE_CEILING", "no", false))).toBe(false);
    expect(isTransportFailure(new Error("x"))).toBe(false);
  });

  test("the client's timeout is the wait budget plus 4 s for every execution tool, not the 10 s default", async () => {
    for (const [action, budget] of Object.entries(WAIT_BUDGET_MS)) {
      const s = stub([{ method: "POST", path: /./, do: result("completed", { action: action as never }) }]);
      await executeCall(s.ctx, { ...call, action: action as never });
      expect(s.calls[0].timeoutMs, action).toBe(budget + 4000);
    }
    expect(WAIT_BUDGET_MS).toEqual({ arm_plan: 2000, enter_position: 8000, scale_in_position: 8000, scale_out_position: 8000, close_position: 6000, flatten_account: 8000, cancel_order: 3000, move_stop: 3000 });
  });

  test("a timeout is followed by ONE read of the result by the same id; found: that result, no second send", async () => {
    for (const first of [timeout(), lost()]) {
      const s = stub([
        { method: "POST", path: /\/v1\/trade\/close$/, do: first },
        { method: "GET", path: /\/v1\/trade\/results\/stub-req-0001$/, do: result("completed") },
      ]);
      const r = await executeCall(s.ctx, call);
      expect(r.isError ?? false).toBe(false);
      expect(JSON.parse((r.content[0] as any).text)).toMatchObject({ state: "completed" });
      expect(s.left()).toBe(0);
    }
  });

  test("REQUEST_NOT_FOUND (it never arrived): the same POST once more with the same id and body", async () => {
    const s = stub([
      { method: "POST", path: /close$/, do: timeout() },
      { method: "GET", path: /results/, do: new BridgeError("REQUEST_NOT_FOUND", "no", false) },
      { method: "POST", path: /close$/, do: result("accepted") },
    ]);
    const r = await executeCall(s.ctx, call);
    expect(r.isError ?? false).toBe(false);
    expect(s.calls[0].body).toEqual(s.calls[2].body);
    expect(s.calls.map((x) => x.method)).toEqual(["POST", "GET", "POST"]);
  });

  test("still no answer: OUTCOME_UNKNOWN with the message that says not to send it again with a new id; never a third send", async () => {
    const s = stub([
      { method: "POST", path: /close$/, do: timeout() },
      { method: "GET", path: /results/, do: new BridgeError("REQUEST_NOT_FOUND", "no", false) },
      { method: "POST", path: /close$/, do: lost() },
    ]);
    await expect(executeCall(s.ctx, call)).rejects.toMatchObject({ code: "OUTCOME_UNKNOWN", message: OUTCOME_UNKNOWN_MESSAGE, details: { requestId: "stub-req-0001" } });
    expect(OUTCOME_UNKNOWN_MESSAGE).toBe("State unknown. Do not send it again with a new id. Read positions and orders, then say what you found.");
    expect(s.left()).toBe(0);
    const s2 = stub([
      { method: "POST", path: /close$/, do: lost() },
      { method: "GET", path: /results/, do: timeout() },
    ]);
    await expect(executeCall(s2.ctx, call)).rejects.toMatchObject({ code: "OUTCOME_UNKNOWN" });
    const s3 = stub([
      { method: "POST", path: /close$/, do: lost() },
      { method: "GET", path: /results/, do: new BridgeError("BRIDGE_UNREACHABLE", "refused", false) },
    ]);
    await expect(executeCall(s3.ctx, call)).rejects.toMatchObject({ code: "OUTCOME_UNKNOWN" });
  });

  test("an error envelope from the bridge (a gate refusal) is never retried; neither is a refused connection (nothing was sent)", async () => {
    for (const err of [new BridgeError("QTY_ABOVE_CEILING", "no", false), new BridgeError("REQUEST_ID_REUSED", "no", false), new BridgeError("BRIDGE_UNREACHABLE", "refused", false), new BridgeError("AGENT_PAUSED", "off", false)]) {
      const s = stub([{ method: "POST", path: /close$/, do: err }]);
      await expect(executeCall(s.ctx, call)).rejects.toBe(err);
      expect(s.calls).toHaveLength(1);
    }
  });

  test("an unknown or rejected state comes back as an MCP error with the full result; the other four do not", async () => {
    for (const [state, isError] of [["requested", false], ["accepted", false], ["pending", false], ["completed", false], ["rejected", true], ["unknown", true]] as const) {
      const s = stub([{ method: "POST", path: /./, do: result(state) }]);
      const r = await executeCall(s.ctx, call);
      expect(r.isError === true, state).toBe(isError);
      expect(JSON.parse((r.content[0] as any).text).state).toBe(state);
    }
  });

  test("reject_draft is not retried by this rule (it has no requestId: it is state-based)", async () => {
    const s = stub([{ method: "POST", path: /reject$/, do: timeout() }]);
    const t = tool("reject_draft");
    await expect(t.handler({ planId: "p_0001" }, s.ctx)).rejects.toMatchObject({ code: "TIMEOUT" });
    expect(s.calls).toHaveLength(1);
  });
});
