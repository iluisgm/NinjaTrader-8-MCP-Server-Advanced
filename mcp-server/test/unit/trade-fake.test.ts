import { afterEach, describe, expect, test } from "vitest";
import { ANSWER_WHILE_PAUSED } from "../../src/fake/server.js";
import { defaultWorld, flatWorld, INSTRUMENT, openFake, rid, worldFor } from "./trade-helpers.js";

/**
 * WP-B1 (DRAFT D-062 to D-069, spec §6.2, §6.3, §7.2): the trade routes of the fake bridge, over HTTP, against a world. What these tests pin is the
 * contract the C# side (WP-B3) and the MCP tools (WP-B2) are built to. Account Sim101 (kind sim) and LIVE-TEST (kind live) behave the same.
 */

type Fake = Awaited<ReturnType<typeof openFake>>;
let f: Fake;
afterEach(async () => f && (await f.close()));

const enter = (over: Record<string, unknown> = {}) => ({ requestId: rid("enter"), account: "Sim101", instrument: INSTRUMENT, hostChartId: "c1", side: "long", qty: 1, stop: { type: "ticks", ticks: 40 }, ...over });
const long2 = { side: "long", qty: 2 };
const scaleIn = (over: Record<string, unknown> = {}) => ({ requestId: rid("add"), account: "Sim101", instrument: INSTRUMENT, qty: 1, expectedPosition: long2, expectedStopPrice: 19950, ...over });
const scaleOut = (over: Record<string, unknown> = {}) => ({ requestId: rid("trim"), account: "Sim101", instrument: INSTRUMENT, qty: 1, expectedPosition: long2, ...over });
const close = (over: Record<string, unknown> = {}) => ({ requestId: rid("close"), account: "Sim101", instrument: INSTRUMENT, expectedPosition: long2, ...over });
const moveStop = (over: Record<string, unknown> = {}) => ({ requestId: rid("move"), account: "Sim101", instrument: INSTRUMENT, expectedPosition: long2, to: { price: 19960 }, expectedStopPrice: 19950, ...over });
const orders = async (account = "Sim101") => (await f.get(`/v1/orders?account=${account}`)).data.orders as any[];
const positions = async (account = "Sim101") => (await f.get(`/v1/positions?account=${account}`)).data.positions as any[];
const working = async (account = "Sim101") => (await orders(account)).filter((o) => ["Accepted", "Working", "PartFilled"].includes(o.state));

describe("enter_position", () => {
  test("a long with a tick stop: the entry fills, the stop is placed for the fill, the plan ends filled, armed by the agent", async () => {
    f = await openFake(flatWorld());
    const r = await f.post("/v1/trade/enter", enter());
    expect(r.status).toBe(200);
    const a = r.data;
    expect(a).toMatchObject({ action: "enter_position", state: "completed", final: true, sent: "yes", replayed: false, account: "Sim101", instrument: INSTRUMENT, actionId: "t_0001", reason: null, warnings: [] });
    expect(a.refs.planId).toBe("p_0001");
    expect(a.fill).toEqual({ requestedQty: 1, filledQty: 1, avgPrice: 20000, partial: false });
    expect(a.stop).toMatchObject({ price: 19990, qty: 1, state: "Working" });
    const o = await orders();
    expect(o.map((x) => [x.name, x.action, x.type, x.state, x.qty, x.filled, x.stopPrice])).toEqual([
      ["AB:p_0001:E", "Buy", "Market", "Filled", 1, 1, null],
      ["AB:p_0001:S", "Sell", "StopMarket", "Working", 1, 0, 19990],
    ]);
    expect(await positions()).toHaveLength(1);
    const plan = (await f.get("/v1/plans/p_0001")).data;
    expect(plan.plan).toMatchObject({ state: "filled", armedBy: "agent", intent: "entry", name: "Entry now (agent)", sizing: { mode: "fixed", qty: 1 }, maxQty: 1 });
    expect(plan.plan.trigger).toEqual({ condition: { now: true } });
    expect(plan.plan.stop).toEqual({ type: "distance", ticks: 40 });
    expect(plan.history.map((h: any) => h.state)).toEqual(["draft", "armed", "triggered", "filled"]);
    const ev = (await f.get("/v1/events?after=0&types=action.changed,plan.changed")).data.events;
    expect(ev.filter((e: any) => e.type === "action.changed").map((e: any) => e.data.state)).toEqual(["completed"]);
  });

  test("a short, and the stop kinds: price, ticks, usd (turned into ticks when the plan is built), a plan rule", async () => {
    f = await openFake(flatWorld());
    const stops = async (over: Record<string, unknown>) => {
      const r = await f.post("/v1/trade/enter", enter(over));
      expect(r.status, JSON.stringify(r.error)).toBe(200);
      const s = r.data.stop?.price;
      await f.post("/v1/trade/flatten", { requestId: rid("flat"), account: "Sim101" });
      return [r.data.state, s];
    };
    expect(await stops({ side: "short", stop: { type: "price", price: 20010 } })).toEqual(["completed", 20010]);
    expect(await stops({ stop: { type: "price", price: 19990.1 } })).toEqual(["completed", 19990]); // rounded to the tick
    expect(await stops({ stop: { type: "ticks", ticks: 20 } })).toEqual(["completed", 19995]);
    // 1 contract, $40 at $2 a point = 20 points of room... no: $40 / ($2 per point x 1) = 20 points = 80 ticks
    expect(await stops({ stop: { type: "usd", usd: 40 } })).toEqual(["completed", 19980]);
    expect(await stops({ qty: 2, stop: { type: "usd", usd: 40 } })).toEqual(["completed", 19990]);
    const rule = { type: "rule", rule: { type: "bar_extreme", bar: { extreme_of_last: 5 }, extreme: "auto", offsetTicks: 10 } };
    expect(await stops({ stop: rule })).toEqual(["completed", 19997.25]);
    const plans = (await f.get("/v1/plans")).data.plans;
    expect(plans.find((p: any) => p.stop.type === "distance" && p.stop.ticks === 80)).toBeDefined();
  });

  test("a stop is required, and exactly one of qty and riskUsd: INVALID_ARGUMENT, nothing sent, the book unchanged", async () => {
    f = await openFake(flatWorld());
    const { stop: _s, ...noStop } = enter() as any;
    for (const [body, field] of [
      [noStop, "stop"],
      [enter({ qty: undefined }), "qty"],
      [enter({ riskUsd: 50 }), "riskUsd"],
      [enter({ stop: { type: "none" } }), "stop.type"],
      [enter({ ultra: true }), "(body)"],
      [enter({ requestId: "short" }), "requestId"],
    ] as const) {
      const r = await f.post("/v1/trade/enter", body);
      expect(r.status, field).toBe(400);
      expect(r.error.code).toBe("INVALID_ARGUMENT");
      expect(r.error.message).toContain("Nothing was sent");
      expect(r.error.details.field, field).toBe(field);
    }
    expect(await orders()).toHaveLength(0);
    expect((await f.get("/v1/plans")).data.plans).toHaveLength(0);
  });

  test("riskUsd sizes from the stop distance; the ceiling cuts it and says so; one contract too big is SETUP_OVERSIZED", async () => {
    f = await openFake(flatWorld());
    // stop 10 points away: $20 a contract
    const a = await f.post("/v1/trade/enter", enter({ qty: undefined, riskUsd: 100, stop: { type: "price", price: 19990 } }));
    expect(a.data).toMatchObject({ state: "completed", fill: { requestedQty: 5, filledQty: 5 }, warnings: [] });
    await f.post("/v1/trade/flatten", { requestId: rid("flat"), account: "Sim101" });
    f.bridge.setCeilingForTest(3);
    const b = await f.post("/v1/trade/enter", enter({ qty: undefined, riskUsd: 100, stop: { type: "price", price: 19990 } }));
    expect(b.data).toMatchObject({ state: "completed", fill: { requestedQty: 3, filledQty: 3 }, warnings: ["QTY_CAPPED_TO_CEILING"] });
    expect(b.data.after.cappedFrom).toBe(5);
    await f.post("/v1/trade/flatten", { requestId: rid("flat"), account: "Sim101" });
    // A-15: one contract already risks more than riskUsd: refused before anything is armed (409), nothing stored, the same requestId can be corrected and resent.
    const plansBefore = (await f.get("/v1/plans")).data.plans.length;
    const body = enter({ qty: undefined, riskUsd: 10, stop: { type: "price", price: 19990 } });
    const c = await f.post("/v1/trade/enter", body);
    expect(c.status).toBe(409);
    expect(c.error.code).toBe("SETUP_OVERSIZED");
    expect(c.error.message).toContain("Nothing was armed or sent");
    expect(await positions()).toHaveLength(0);
    expect((await f.get("/v1/plans")).data.plans).toHaveLength(plansBefore);   // nothing was stored by the refusal
    const fixed = await f.post("/v1/trade/enter", { ...body, riskUsd: 40 });
    expect(fixed.status).toBe(200);
    expect(fixed.data).toMatchObject({ state: "completed", replayed: false, fill: { filledQty: 2 } });
  });

  test("A-17: a usd stop with riskUsd: riskUsd sizes the quantity, the stop is only the distance of one contract", async () => {
    f = await openFake(flatWorld());
    // $100 at $2 a point = 50 points = 200 ticks for 1 contract; riskUsd 200 then buys 2 contracts at that distance ($200 of risk in all).
    const r = await f.post("/v1/trade/enter", enter({ qty: undefined, riskUsd: 200, stop: { type: "usd", usd: 100 } }));
    expect(r.status, JSON.stringify(r.error)).toBe(200);
    expect(r.data).toMatchObject({ state: "completed", fill: { requestedQty: 2, filledQty: 2 }, stop: { price: 19950, qty: 2 } });
    const plan = (await f.get(`/v1/plans/${r.data.refs.planId}`)).data.plan;
    expect(plan.stop).toEqual({ type: "distance", ticks: 200 });
    expect(plan.sizing).toEqual({ mode: "risk", riskUsd: 200 });
    // and with a quantity the dollars are the loss of the whole position: $100 for 2 contracts = 25 points
    await f.post("/v1/trade/flatten", { requestId: rid("flat"), account: "Sim101" });
    const q = await f.post("/v1/trade/enter", enter({ qty: 2, stop: { type: "usd", usd: 100 } }));
    expect(q.data).toMatchObject({ state: "completed", stop: { price: 19975, qty: 2 } });
  });

  test("maxRiskUsd is a cap on qty x distance x point value: RISK_EXCEEDED refuses before anything is armed (A-15)", async () => {
    f = await openFake(flatWorld());
    const body = enter({ qty: 2, stop: { type: "price", price: 19990 }, maxRiskUsd: 30 });
    const r = await f.post("/v1/trade/enter", body);
    expect(r.status).toBe(409);
    expect(r.error.code).toBe("RISK_EXCEEDED");
    // the same requestId, corrected, goes through: the refusal did not use the id up
    const ok = await f.post("/v1/trade/enter", { ...body, maxRiskUsd: 40 });
    expect(ok.status).toBe(200);
    expect(ok.data).toMatchObject({ state: "completed", replayed: false });
  });

  test("a stop on the wrong side or inside the minimum distance, and a stray working order: refused before anything is armed, 409 (A-15)", async () => {
    f = await openFake(flatWorld());
    for (const [stop, code] of [
      [{ type: "price", price: 20010 }, "STOP_WRONG_SIDE"],
      [{ type: "price", price: 19999.5 }, "STOP_TOO_CLOSE"],
      [{ type: "ticks", ticks: 2 }, "STOP_TOO_CLOSE"],
      [{ type: "rule", rule: { type: "bar_extreme", bar: { trigger_bar: true }, extreme: "auto" } }, "STOP_UNRESOLVED"],
    ] as const) {
      const r = await f.post("/v1/trade/enter", enter({ stop }));
      expect(r.status, code).toBe(409);
      expect(r.error.code, code).toBe(code);
      expect(r.error.message).toContain("Nothing was armed or sent");
    }
    expect(await orders()).toHaveLength(0);
    expect((await f.get("/v1/plans")).data.plans).toHaveLength(0); // no plan, no draft, nothing stored
    f.bridge.book.place({ account: "Sim101", instrument: INSTRUMENT, name: "Stray", action: "Sell", type: "Limit", qty: 1, limitPrice: 20100 });
    const body = enter();
    const stray = await f.post("/v1/trade/enter", body);
    expect(stray.status).toBe(409);
    expect(stray.error.code).toBe("WORKING_ORDERS_PRESENT");
    // the stray order is cancelled (on his words) and the very same request, same requestId, goes through
    const strayId = (await orders()).find((o) => o.name === "Stray").orderId;
    expect((await f.post("/v1/trade/cancel-order", { requestId: rid("cancel"), account: "Sim101", orderId: strayId })).data.state).toBe("completed");
    const again = await f.post("/v1/trade/enter", body);
    expect(again.status).toBe(200);
    expect(again.data).toMatchObject({ state: "completed", replayed: false });
    // and the refusals were in the ledger as rejected, sent: no (not pinned), so the id stayed free
    expect(f.bridge.ledger.find(body.requestId)).toMatchObject({ pinned: true, state: "completed" });
  });

  test("an entry while a position is open is POSITION_MISMATCH before anything is armed", async () => {
    f = await openFake(defaultWorld());
    const r = await f.post("/v1/trade/enter", enter());
    expect(r.status).toBe(409);
    expect(r.error.code).toBe("POSITION_MISMATCH");
    expect((await f.get("/v1/plans")).data.plans).toHaveLength(0);
  });

  test("ceiling: an explicit quantity over it is refused, never cut; at the ceiling is fine; none means none", async () => {
    f = await openFake(flatWorld());
    const over = await f.post("/v1/trade/enter", enter({ qty: 11 }));
    expect(over.status).toBe(422);
    expect(over.error.code).toBe("QTY_ABOVE_CEILING");
    expect(over.error.details).toEqual({ requested: 11, position: 0, ceiling: 10, allowed: 10 });
    expect(over.error.message).toBe("The contract ceiling is 10 and this would make 11. Nothing was sent. Only you change the ceiling, in the bridge window (Settings).");
    expect(await orders()).toHaveLength(0);
    const at = await f.post("/v1/trade/enter", enter({ qty: 10 }));
    expect(at.data).toMatchObject({ state: "completed", fill: { filledQty: 10 } });
    await f.post("/v1/trade/flatten", { requestId: rid("flat"), account: "Sim101" });
    f.bridge.setCeilingForTest(null);
    expect((await f.post("/v1/trade/enter", enter({ qty: 40 }))).data.state).toBe("completed");
  });

  test("the rejection faults: entry rejected, stop rejected (the position is flattened), stop not acknowledged in time", async () => {
    f = await openFake(flatWorld((w) => (w.faults.rejectEntry = true)));
    const a = await f.post("/v1/trade/enter", enter());
    expect(a.data).toMatchObject({ state: "rejected", sent: "yes", reason: { code: "ENTRY_REJECTED" } });
    expect(await positions()).toHaveLength(0);
    expect((await f.get(`/v1/plans/${a.data.refs.planId}`)).data.plan.stateReason).toBe("ENTRY_REJECTED");
    await f.close();

    for (const fault of [(w: any) => (w.faults.rejectStop = true), (w: any) => (w.faults.delayStopAckMs = 3500)]) {
      f = await openFake(flatWorld(fault));
      const b = await f.post("/v1/trade/enter", enter({ qty: 2 }));
      expect(b.data).toMatchObject({ state: "rejected", final: true, reason: { code: "STOP_REJECTED" }, warnings: ["FLATTENED_BY_STOP_RULE"], fill: { filledQty: 2 } });
      expect(await positions()).toHaveLength(0);
      expect((await orders()).map((o) => [o.name, o.state])).toEqual([
        ["AB:p_0001:E", "Filled"],
        ["AB:p_0001:S", "Rejected"],
        ["AB:p_0001:X", "Filled"],
      ]);
      expect((await f.get("/v1/plans/p_0001")).data.plan.stateReason).toBe("STOP_REJECTED");
      await f.close();
    }
    f = await openFake(flatWorld());
  });

  test("a partial fill: the remainder is cancelled after 5 s, the stop covers what filled, completed with partial true", async () => {
    f = await openFake(flatWorld((w) => (w.fills = { partialFirst: 1 })));
    const r = await f.post("/v1/trade/enter", enter({ qty: 3 }));
    expect(r.data).toMatchObject({ state: "completed", fill: { requestedQty: 3, filledQty: 1, partial: true }, stop: { qty: 1 } });
    expect((await positions())[0].qty).toBe(1);
    expect((await orders()).map((o) => [o.name, o.state, o.filled])).toEqual([
      ["AB:p_0001:E", "Cancelled", 1],
      ["AB:p_0001:S", "Working", 0],
    ]);
    expect((await f.get("/v1/plans/p_0001")).data.plan.stateReason).toBe("PARTIAL");
  });

  test("a fill that takes longer than the wait budget answers pending; the later fill completes the same request", async () => {
    f = await openFake(flatWorld((w) => (w.fills = { delayMs: 10000 })));
    const body = enter({ qty: 2 });
    const r = await f.post("/v1/trade/enter", body);
    expect(r.data).toMatchObject({ state: "pending", final: false, sent: "yes", fill: { requestedQty: 2, filledQty: 0 } });
    expect(await positions()).toHaveLength(0);
    // the same id while it is still in flight: the stored pending answer, replayed, no second order
    const again = await f.post("/v1/trade/enter", body);
    expect(again.data).toMatchObject({ state: "pending", replayed: true, actionId: r.data.actionId });
    expect(await orders()).toHaveLength(1);
    expect(f.bridge.flushFills()).toBe(1);
    const done = (await f.get(`/v1/trade/results/${body.requestId}`)).data;
    expect(done).toMatchObject({ state: "completed", final: true, fill: { filledQty: 2 }, stop: { qty: 2 } });
    const ev = (await f.get("/v1/events?after=0&types=action.changed")).data.events.map((e: any) => e.data.state);
    expect(ev).toEqual(["pending", "completed"]);
  });
});

describe("a plan of the bridge is triggered: its entry and stop are in flight (the double-close guard)", () => {
  test("add, trim, close, move stop and close out of the account refuse MANAGER_BUSY with the planId; cancelling another order is fine; when the plan ends they work", async () => {
    f = await openFake(defaultWorld());
    const d = (await f.post("/v1/plans", planDraft())).data.plan;
    f.bridge.plans.armForTest(d.planId);
    f.bridge.plans.moveForTest(d.planId, "triggered");
    const refused = async (path: string, body: Record<string, unknown>) => {
      const r = await f.post(path, body);
      expect(r.status, path).toBe(409);
      expect(r.error.code, path).toBe("MANAGER_BUSY");
      expect(r.error.details.planId, path).toBe(d.planId);
      expect(r.error.message, path).toContain("is triggered");
      expect(r.error.message, path).toContain("Nothing was sent");
    };
    await refused("/v1/trade/scale-in", scaleIn());
    await refused("/v1/trade/scale-out", scaleOut());
    await refused("/v1/trade/close", close());
    await refused("/v1/trade/close", close({ qty: 1 }));
    await refused("/v1/trade/move-stop", moveStop());
    await refused("/v1/trade/flatten", { requestId: rid("flat"), account: "Sim101" });
    await refused("/v1/trade/flatten", { requestId: rid("flat"), account: "Sim101", instruments: [INSTRUMENT] });
    expect(await positions()).toHaveLength(1); // nothing happened to the position, the stop, or any order
    expect((await working())[0].stopPrice).toBe(19950);
    // another account is not affected; a plan on another instrument would not be either
    expect((await f.post("/v1/trade/flatten", { requestId: rid("flat"), account: "LIVE-TEST" })).status).toBe(200);
    // cancelling an order that is not the plan's own is allowed
    f.bridge.book.place({ account: "Sim101", instrument: INSTRUMENT, name: "Other", action: "Sell", type: "Limit", qty: 1, limitPrice: 20100 });
    const other = (await orders()).find((o) => o.name === "Other");
    expect((await f.post("/v1/trade/cancel-order", { requestId: rid("cancel"), account: "Sim101", orderId: other.orderId })).data.state).toBe("completed");
    // the same refused request is not used up: once the plan has ended it goes through
    f.bridge.plans.moveForTest(d.planId, "filled");
    const body = close();
    expect((await f.post("/v1/trade/close", body)).data).toMatchObject({ state: "completed", replayed: false });
  });
});

describe("the gate on every trade route", () => {
  test("Agent off: 423 AGENT_PAUSED on every new route, and none of them is on the answers-while-paused list", async () => {
    f = await openFake(defaultWorld());
    const routes = f.bridge.routeList().filter((r) => /\/v1\/trade\/|\/v1\/notices|\/plans\/\{planId\}\/(arm|reject)/.test(r));
    expect(routes).toHaveLength(11);
    for (const r of routes) expect(ANSWER_WHILE_PAUSED, r).not.toContain(r);
    f.bridge.switches.agent = false;
    for (const r of routes) {
      const [method, path] = r.split(" ");
      const res = await f.call(method, path.replace("{planId}", "p_0001").replace("{requestId}", "req-00001"), method === "GET" ? undefined : {});
      expect(res.status, r).toBe(423);
      expect(res.error.code, r).toBe("AGENT_PAUSED");
    }
  });

  test("Plan orders on DRY RUN: every direct operation and enter refuse ORDERS_DRY, nothing is sent; arm_plan is not refused", async () => {
    f = await openFake(defaultWorld());
    f.bridge.switches.orders = "dry";
    const before = JSON.stringify(await orders());
    for (const [path, body] of [
      ["/v1/trade/enter", enter({ account: "Sim101" })],
      ["/v1/trade/scale-in", scaleIn()],
      ["/v1/trade/scale-out", scaleOut()],
      ["/v1/trade/close", close()],
      ["/v1/trade/flatten", { requestId: rid("flat"), account: "Sim101" }],
      ["/v1/trade/cancel-order", { requestId: rid("canc"), account: "Sim101", orderId: "ord-0001" }],
      ["/v1/trade/move-stop", moveStop()],
    ] as const) {
      const r = await f.post(path, body);
      expect(r.status, path).toBe(409);
      expect(r.error.code, path).toBe("ORDERS_DRY");
    }
    expect(JSON.stringify(await orders())).toBe(before);
  });

  test("Plans off: risk-increasing operations are PLANS_OFF; cancel, close, flatten, scale out and a tightening stop move are allowed", async () => {
    f = await openFake(defaultWorld());
    f.bridge.switches.plans = false;
    expect((await f.post("/v1/trade/scale-in", scaleIn())).error.code).toBe("PLANS_OFF");
    expect((await f.post("/v1/trade/move-stop", moveStop({ to: { price: 19900 }, allowLoosen: true }))).error.code).toBe("PLANS_OFF");
    expect((await f.post("/v1/trade/move-stop", moveStop())).data.state).toBe("completed"); // tighten
    expect((await f.post("/v1/trade/scale-out", scaleOut({ expectedPosition: long2 }))).data.state).toBe("completed");
    expect((await f.post("/v1/trade/close", close({ expectedPosition: { side: "long", qty: 1 } }))).data.state).toBe("completed");
    expect((await f.post("/v1/trade/flatten", { requestId: rid("flat"), account: "Sim101" })).data.state).toBe("completed");
  });

  test("unknown account and a disconnected one", async () => {
    f = await openFake(defaultWorld((w: any) => (w.accounts[1].connected = false)));
    const a = await f.post("/v1/trade/flatten", { requestId: rid("flat"), account: "Nobody" });
    expect([a.status, a.error.code]).toEqual([404, "ACCOUNT_NOT_FOUND"]);
    const b = await f.post("/v1/trade/flatten", { requestId: rid("flat"), account: "LIVE-TEST" });
    expect([b.status, b.error.code]).toEqual([409, "ACCOUNT_NOT_CONNECTED"]);
  });

  test("daily loss: a blocked account with the guard on refuses entries and allows closes; with the guard off nothing blocks", async () => {
    f = await openFake(flatWorld());
    f.bridge.tradeSettings.set("Sim101", { lossUsd: 500 });
    expect((await f.get("/v1/status")).data.dailyLoss[0].status.blocked).toBe(true);
    const r = await f.post("/v1/trade/enter", enter());
    expect([r.status, r.error.code]).toEqual([409, "DAILY_LOSS_LIMIT"]);
    expect(await orders()).toHaveLength(0);
    f.bridge.book.setPosition("Sim101", INSTRUMENT, "long", 1, 20000);
    expect((await f.post("/v1/trade/close", close({ expectedPosition: { side: "long", qty: 1 } }))).data.state).toBe("completed");
    f.bridge.tradeSettings.set("Sim101", { guard: false });
    expect((await f.get("/v1/status")).data.dailyLoss[0].status.blocked).toBe(false); // turning the guard off lifts the block at once
    expect((await f.post("/v1/trade/enter", enter())).data.state).toBe("completed");
    // an account with no record is not blocked either
    const live = await f.post("/v1/trade/enter", enter({ account: "LIVE-TEST" }));
    expect(live.data.state).toBe("completed");
  });

  test("a refusal is not pinned: the same requestId is evaluated afresh after the trader flips a switch", async () => {
    f = await openFake(flatWorld());
    f.bridge.switches.plans = false;
    const body = enter();
    expect((await f.post("/v1/trade/enter", body)).error.code).toBe("PLANS_OFF");
    const row = (await f.get(`/v1/trade/results/${body.requestId}`)).data;
    expect(row).toMatchObject({ state: "rejected", sent: "no", reason: { code: "PLANS_OFF" } });
    f.bridge.switches.plans = true;
    const ok = await f.post("/v1/trade/enter", body);
    expect(ok.data).toMatchObject({ state: "completed", replayed: false });
    // and now it is pinned: the same call is the stored result
    expect((await f.post("/v1/trade/enter", body)).data).toMatchObject({ state: "completed", replayed: true, actionId: ok.data.actionId });
  });
});

describe("the request ledger", () => {
  test("a duplicate (same id, same body) is one action and replayed: true; the order book shows one", async () => {
    f = await openFake(defaultWorld());
    const body = moveStop();
    const a = await f.post("/v1/trade/move-stop", body);
    const b = await f.post("/v1/trade/move-stop", body);
    expect(a.data).toMatchObject({ state: "completed", replayed: false });
    expect(b.data).toMatchObject({ state: "completed", replayed: true, actionId: a.data.actionId });
    expect(b.data.after).toEqual(a.data.after);
    expect((await f.get("/v1/events?after=0&types=order.changed")).data.events.filter((e: any) => e.data.stopPrice === 19960)).toHaveLength(1);
  });

  test("the same id with another body, or for another tool, is REQUEST_ID_REUSED and does nothing", async () => {
    f = await openFake(defaultWorld());
    const body = moveStop();
    await f.post("/v1/trade/move-stop", body);
    const other = await f.post("/v1/trade/move-stop", { ...body, to: { price: 19970 }, expectedStopPrice: 19960 });
    expect([other.status, other.error.code]).toEqual([409, "REQUEST_ID_REUSED"]);
    const tool = await f.post("/v1/trade/close", close({ requestId: body.requestId }));
    expect([tool.status, tool.error.code]).toEqual([409, "REQUEST_ID_REUSED"]);
    expect((await working())[0].stopPrice).toBe(19960);
  });

  test("get result: the stored row, and REQUEST_NOT_FOUND for an id the bridge never saw", async () => {
    f = await openFake(defaultWorld());
    const body = moveStop();
    const a = await f.post("/v1/trade/move-stop", body);
    const r = await f.get(`/v1/trade/results/${body.requestId}`);
    expect(r.data).toEqual({ ...a.data });
    const none = await f.get("/v1/trade/results/never-sent-id");
    expect([none.status, none.error.code]).toEqual([404, "REQUEST_NOT_FOUND"]);
  });

  test("the response is dropped after the action ran: the client sees a broken connection, the result is there by its id", async () => {
    f = await openFake(defaultWorld((w: any) => (w.faults.dropResponseAfterExecute = ["POST /v1/trade/close"])));
    const body = close();
    await expect(f.post("/v1/trade/close", body)).rejects.toThrow();
    expect(await positions()).toHaveLength(0); // it did execute
    const r = await f.get(`/v1/trade/results/${body.requestId}`);
    expect(r.data).toMatchObject({ state: "completed", final: true, fill: { filledQty: 2 } });
    // once per entry: the same call again is the replay, and the drop is spent
    const again = await f.post("/v1/trade/close", body);
    expect(again.data).toMatchObject({ state: "completed", replayed: true });
  });

  test("a restart between send and reply: the row is unknown BRIDGE_RESTARTED, a replay does not act twice", async () => {
    f = await openFake(defaultWorld((w: any) => (w.faults.restartBetween = true)));
    const body = scaleOut();
    await expect(f.post("/v1/trade/scale-out", body)).rejects.toThrow();
    const r = (await f.get(`/v1/trade/results/${body.requestId}`)).data;
    expect(r).toMatchObject({ state: "unknown", final: true, sent: "maybe", reason: { code: "BRIDGE_RESTARTED" } });
    expect((await positions())[0].qty).toBe(1); // the trim did happen
    const again = await f.post("/v1/trade/scale-out", body);
    expect(again.data).toMatchObject({ state: "unknown", replayed: true });
    expect((await positions())[0].qty).toBe(1); // and did not happen twice
    // the fault is spent: the next request works
    expect((await f.post("/v1/trade/scale-out", scaleOut({ expectedPosition: { side: "long", qty: 1 }, qty: 1, requestId: rid("trim") }))).error.code).toBe("INVALID_ARGUMENT"); // qty 1 is the whole position: close_position
  });

  test("restart: switches, ceiling, daily-loss settings, drafts and the ledger are as before; armed plans are disarmed BRIDGE_RESTARTED; cursors answer gap", async () => {
    f = await openFake(defaultWorld());
    const draft = await f.post("/v1/plans", planDraft());
    const armed = await f.post("/v1/plans", planDraft({ name: "second" }));
    await f.post(`/v1/plans/${armed.data.plan.planId}/arm`, { requestId: rid("arm"), account: "Sim101", revision: 1, hash: armed.data.plan.hash });
    const done = await f.post("/v1/trade/move-stop", moveStop());
    f.bridge.switches.plans = false;
    f.bridge.setCeilingForTest(7);
    const cursor = (await f.get("/v1/events")).data.next;
    f.bridge.restartForTest();
    expect((await f.get(`/v1/plans/${draft.data.plan.planId}`)).data.plan.state).toBe("draft");
    expect((await f.get(`/v1/plans/${armed.data.plan.planId}`)).data.plan).toMatchObject({ state: "disarmed", stateReason: "BRIDGE_RESTARTED" });
    expect((await f.get(`/v1/trade/results/${done.data.requestId}`)).data.state).toBe("completed");
    const s = (await f.get("/v1/status")).data;
    expect(s.switches.plans).toBe(false);
    expect(s.config.maxQtyCeiling).toBe(7);
    expect(s.dailyLoss[0]).toMatchObject({ account: "Sim101", guard: "on" });
    expect((await f.get(`/v1/events?after=${cursor + 100}`)).data.gap).toBe(true);
  });
});

describe("scale_in_position", () => {
  test("adds at market, then grows the one working stop to the whole position at its own price", async () => {
    f = await openFake(defaultWorld());
    const r = await f.post("/v1/trade/scale-in", scaleIn({ qty: 3 }));
    expect(r.data).toMatchObject({ state: "completed", fill: { requestedQty: 3, filledQty: 3 }, stop: { price: 19950, qty: 5, state: "Working" }, before: { position: { qty: 2 } }, after: { position: { qty: 5 } } });
    expect((await positions())[0]).toMatchObject({ qty: 5, avgPrice: 20000 });
    expect((await working()).map((o) => [o.name, o.qty, o.stopPrice])).toEqual([["ForeignStop", 5, 19950]]);
  });

  test("refusals: stale position, ceiling counts the position, the stop must be the one read, no stop, two stops", async () => {
    f = await openFake(defaultWorld());
    expect((await f.post("/v1/trade/scale-in", scaleIn({ expectedPosition: { side: "long", qty: 1 } }))).error.code).toBe("POSITION_MISMATCH");
    const over = await f.post("/v1/trade/scale-in", scaleIn({ qty: 9 }));
    expect(over.error.code).toBe("QTY_ABOVE_CEILING");
    expect(over.error.details).toEqual({ requested: 9, position: 2, ceiling: 10, allowed: 8 });
    expect((await f.post("/v1/trade/scale-in", scaleIn({ expectedStopPrice: 19951 }))).error.code).toBe("STOP_CHANGED");
    f.bridge.book.place({ account: "Sim101", instrument: INSTRUMENT, name: "Second", action: "Sell", type: "StopMarket", qty: 2, stopPrice: 19900 });
    expect((await f.post("/v1/trade/scale-in", scaleIn())).error.code).toBe("STOP_AMBIGUOUS");
    await f.close();
    f = await openFake(defaultWorld((w: any) => (w.orders = [])));
    expect((await f.post("/v1/trade/scale-in", scaleIn())).error.code).toBe("STOP_MISSING");
  });

  test("if the stop cannot grow, the added contracts are closed and the call is rejected", async () => {
    f = await openFake(defaultWorld((w: any) => (w.faults.rejectChange = true)));
    const r = await f.post("/v1/trade/scale-in", scaleIn());
    expect(r.data).toMatchObject({ state: "rejected", reason: { code: "STOP_NOT_GROWN" }, warnings: ["ADD_CLOSED_STOP_NOT_GROWN"] });
    expect((await positions())[0].qty).toBe(2);
    expect((await working())[0]).toMatchObject({ qty: 2, stopPrice: 19950 });
  });

  test("a rejected add changes nothing; a partial fill counts and the stop grows by what filled", async () => {
    f = await openFake(defaultWorld((w: any) => (w.faults.rejectEntry = true)));
    expect((await f.post("/v1/trade/scale-in", scaleIn())).data).toMatchObject({ state: "rejected", reason: { code: "ENTRY_REJECTED" } });
    expect((await positions())[0].qty).toBe(2);
    await f.close();
    f = await openFake(defaultWorld((w: any) => (w.fills = { partialFirst: 1 })));
    const r = await f.post("/v1/trade/scale-in", scaleIn({ qty: 3 }));
    expect(r.data).toMatchObject({ state: "completed", fill: { requestedQty: 3, filledQty: 1, partial: true }, stop: { qty: 3 } });
  });
});

describe("scale_out_position and close_position", () => {
  test("scale out: the stop is resized first, then the exit; the stop covers exactly the remainder", async () => {
    f = await openFake(defaultWorld());
    const r = await f.post("/v1/trade/scale-out", scaleOut());
    expect(r.data).toMatchObject({ state: "completed", fill: { requestedQty: 1, filledQty: 1 }, stop: { qty: 1, price: 19950 }, before: { position: { qty: 2 }, stopQty: 2 }, after: { position: { qty: 1 } } });
    // the order of events: the stop change came before the exit order
    const ev = (await f.get("/v1/events?after=0&types=order.changed")).data.events.map((e: any) => [e.data.orderId, e.data.qty, e.data.state]);
    expect(ev[0]).toEqual(["ord-0001", 1, "Working"]);
    expect(ev[1][0]).toBe("ord-0003"); // ord-0002 is the other account's stop in the default world
  });

  test("scale out refusals: all the position is close_position's; exit rejected restores the stop; stop change rejected means no exit", async () => {
    f = await openFake(defaultWorld((w: any) => (w.faults.rejectExit = true)));
    const whole = await f.post("/v1/trade/scale-out", scaleOut({ qty: 2 }));
    expect([whole.status, whole.error.code]).toEqual([400, "INVALID_ARGUMENT"]);
    const r = await f.post("/v1/trade/scale-out", scaleOut());
    expect(r.data).toMatchObject({ state: "rejected", reason: { code: "EXIT_REJECTED" }, stop: { qty: 2 } });
    expect((await positions())[0].qty).toBe(2);
    expect((await working())[0].qty).toBe(2); // the restore step
    await f.close();
    f = await openFake(defaultWorld((w: any) => (w.faults.rejectChange = true)));
    const c = await f.post("/v1/trade/scale-out", scaleOut());
    expect(c.data).toMatchObject({ state: "rejected", reason: { code: "CHANGE_REJECTED" } });
    expect((await orders()).filter((o) => o.name.startsWith("AB:"))).toHaveLength(0);
  });

  test("close all: every working order of the instrument is cancelled whoever placed it, the position is flat", async () => {
    f = await openFake(defaultWorld());
    f.bridge.book.place({ account: "Sim101", instrument: INSTRUMENT, name: "Target1", action: "Sell", type: "Limit", qty: 2, limitPrice: 20100 });
    const r = await f.post("/v1/trade/close", close());
    expect(r.data).toMatchObject({ state: "completed", fill: { requestedQty: 2, filledQty: 2 }, after: { position: null, cancelledOrders: ["ord-0001", "ord-0003"] } });
    expect(await positions()).toHaveLength(0);
    expect(await working()).toHaveLength(0);
  });

  test("close part is scale out; a short is closed by the opposite order and never reverses; flat is NO_POSITION", async () => {
    f = await openFake(defaultWorld((w: any) => {
      w.positions[0].side = "short";
      w.orders[0].action = "BuyToCover";
      w.orders[0].stopPrice = 20050;
    }));
    const part = await f.post("/v1/trade/close", close({ qty: 1, expectedPosition: { side: "short", qty: 2 } }));
    expect(part.data).toMatchObject({ state: "completed", fill: { filledQty: 1 }, stop: { qty: 1 }, after: { position: { side: "short", qty: 1 } } });
    expect((await orders()).find((o) => o.name.startsWith("AB:"))).toMatchObject({ action: "BuyToCover" });
    const more = await f.post("/v1/trade/close", close({ qty: 5, expectedPosition: { side: "short", qty: 1 } }));
    expect([more.status, more.error.code]).toEqual([400, "INVALID_ARGUMENT"]);
    const all = await f.post("/v1/trade/close", close({ expectedPosition: { side: "short", qty: 1 } }));
    expect(all.data.state).toBe("completed");
    const flat = await f.post("/v1/trade/close", close({ expectedPosition: { side: "short", qty: 1 } }));
    expect([flat.status, flat.error.code]).toEqual([409, "NO_POSITION"]);
  });

  test("close rejected: the working orders were already cancelled, the answer says UNPROTECTED", async () => {
    f = await openFake(defaultWorld((w: any) => (w.faults.rejectExit = true)));
    const r = await f.post("/v1/trade/close", close());
    expect(r.data).toMatchObject({ state: "rejected", reason: { code: "EXIT_REJECTED" }, warnings: ["UNPROTECTED"] });
    expect((await positions())[0].qty).toBe(2);
  });
});

describe("flatten_account", () => {
  test("cancels every working order, closes every position, disarms armed plans of the account", async () => {
    f = await openFake(defaultWorld());
    const d = await f.post("/v1/plans", planDraft());
    await f.post(`/v1/plans/${d.data.plan.planId}/arm`, { requestId: rid("arm"), account: "Sim101", revision: 1, hash: d.data.plan.hash });
    const r = await f.post("/v1/trade/flatten", { requestId: rid("flat"), account: "Sim101" });
    expect(r.data).toMatchObject({ state: "completed", after: { cancelledOrders: ["ord-0001"], plansDisarmed: [d.data.plan.planId] }, before: { positions: [{ instrument: INSTRUMENT, side: "long", qty: 2 }] } });
    expect(await positions()).toHaveLength(0);
    expect(await working()).toHaveLength(0);
    expect((await f.get(`/v1/plans/${d.data.plan.planId}`)).data.plan).toMatchObject({ state: "disarmed", stateReason: "DISARMED_BY_FLATTEN" });
    // the other account is not touched
    expect(await positions("LIVE-TEST")).toHaveLength(1);
    expect(await working("LIVE-TEST")).toHaveLength(1);
  });

  test("named instruments; an unknown one is INSTRUMENT_NOT_FOUND; an empty account is completed; an account whose daily loss is blocked can still be flattened", async () => {
    f = await openFake(defaultWorld());
    const bad = await f.post("/v1/trade/flatten", { requestId: rid("flat"), account: "Sim101", instruments: ["NOPE 12-26"] });
    expect([bad.status, bad.error.code]).toEqual([404, "INSTRUMENT_NOT_FOUND"]);
    f.bridge.tradeSettings.set("Sim101", { lossUsd: 900 });
    const r = await f.post("/v1/trade/flatten", { requestId: rid("flat"), account: "Sim101", instruments: [INSTRUMENT] });
    expect(r.data.state).toBe("completed");
    const empty = await f.post("/v1/trade/flatten", { requestId: rid("flat"), account: "Sim101" });
    expect(empty.data).toMatchObject({ state: "completed", after: { positions: [], cancelledOrders: [], plansDisarmed: [] } });
  });
});

describe("cancel_order", () => {
  test("cancels one order; the last protective stop of an open position says UNPROTECTED", async () => {
    f = await openFake(defaultWorld());
    const r = await f.post("/v1/trade/cancel-order", { requestId: rid("canc"), account: "Sim101", orderId: "ord-0001", expectName: "ForeignStop" });
    expect(r.data).toMatchObject({ state: "completed", warnings: ["UNPROTECTED"], refs: { orderIds: ["ord-0001"] }, before: { order: { state: "Working" } }, after: { order: { state: "Cancelled" } } });
  });

  test("not found, wrong name, wrong account, already finished; a limit order away from the stop is not UNPROTECTED", async () => {
    f = await openFake(defaultWorld());
    const id = () => rid("canc");
    expect((await f.post("/v1/trade/cancel-order", { requestId: id(), account: "Sim101", orderId: "ord-9999" })).error.code).toBe("ORDER_NOT_FOUND");
    expect((await f.post("/v1/trade/cancel-order", { requestId: id(), account: "Sim101", orderId: "ord-0001", expectName: "Other" })).error.code).toBe("ORDER_NOT_FOUND");
    expect((await f.post("/v1/trade/cancel-order", { requestId: id(), account: "LIVE-TEST", orderId: "ord-0001" })).error.code).toBe("ACCOUNT_MISMATCH");
    f.bridge.book.place({ account: "Sim101", instrument: INSTRUMENT, name: "Target1", action: "Sell", type: "Limit", qty: 2, limitPrice: 20100 });
    const t = await f.post("/v1/trade/cancel-order", { requestId: id(), account: "Sim101", orderId: "ord-0003" });
    expect(t.data).toMatchObject({ state: "completed", warnings: [] });
    const again = await f.post("/v1/trade/cancel-order", { requestId: id(), account: "Sim101", orderId: "ord-0003" });
    expect([again.status, again.error.code, again.error.details]).toEqual([409, "ORDER_NOT_WORKING", { state: "Cancelled" }]);
  });

  test("the stop of a triggered plan is MANAGER_BUSY; a rejected cancel leaves the order", async () => {
    f = await openFake(flatWorld());
    await f.post("/v1/trade/enter", enter());
    // the plan is `filled` once the entry filled: a filled plan's stop is not managed by it, so it can be cancelled; make the plan triggered again to test the rule
    const plan = f.bridge.plans.all()[0];
    (plan as any).state = "triggered";
    const r = await f.post("/v1/trade/cancel-order", { requestId: rid("canc"), account: "Sim101", orderId: "ord-0002" });
    expect([r.status, r.error.code]).toEqual([409, "MANAGER_BUSY"]);
    (plan as any).state = "filled";
    f.bridge.book.faults.rejectChange = true;
    const rej = await f.post("/v1/trade/cancel-order", { requestId: rid("canc"), account: "Sim101", orderId: "ord-0002" });
    expect(rej.data).toMatchObject({ state: "rejected", reason: { code: "CANCEL_REJECTED" } });
    expect((await working())).toHaveLength(1);
  });
});

describe("move_stop", () => {
  test("tighten, same, breakeven with an offset; the answer carries before, after and the direction", async () => {
    f = await openFake(defaultWorld());
    const a = await f.post("/v1/trade/move-stop", moveStop());
    expect(a.data).toMatchObject({ state: "completed", before: { stopPrice: 19950 }, after: { stopPrice: 19960, direction: "tighten" }, stop: { price: 19960, qty: 2 }, warnings: [] });
    const same = await f.post("/v1/trade/move-stop", moveStop({ expectedStopPrice: 19960, to: { price: 19960 } }));
    expect(same.data).toMatchObject({ state: "completed", sent: "no", after: { direction: "same" } });
    f.bridge.book.setLast(INSTRUMENT, 20020);
    const be = await f.post("/v1/trade/move-stop", moveStop({ expectedStopPrice: 19960, to: { breakeven: true, offsetTicks: 2 } }));
    expect(be.data).toMatchObject({ state: "completed", after: { stopPrice: 20000.5, direction: "tighten" } });
  });

  test("a loosening move needs allowLoosen: WOULD_LOOSEN_STOP otherwise; with it the answer says STOP_LOOSENED", async () => {
    f = await openFake(defaultWorld());
    const no = await f.post("/v1/trade/move-stop", moveStop({ to: { price: 19900 } }));
    expect([no.status, no.error.code, no.error.details]).toEqual([409, "WOULD_LOOSEN_STOP", { from: 19950, to: 19900 }]);
    expect((await working())[0].stopPrice).toBe(19950);
    const yes = await f.post("/v1/trade/move-stop", moveStop({ to: { price: 19900 }, allowLoosen: true }));
    expect(yes.data).toMatchObject({ state: "completed", warnings: ["STOP_LOOSENED"], after: { stopPrice: 19900, direction: "loosen" } });
  });

  test("side and distance: STOP_WRONG_SIDE, STOP_TOO_CLOSE; stale price: STOP_CHANGED; two stops: STOP_AMBIGUOUS unless orderId; none: STOP_MISSING", async () => {
    f = await openFake(defaultWorld());
    expect((await f.post("/v1/trade/move-stop", moveStop({ to: { price: 20001 } }))).error.code).toBe("STOP_WRONG_SIDE");
    expect((await f.post("/v1/trade/move-stop", moveStop({ to: { price: 19999.5 } }))).error.code).toBe("STOP_TOO_CLOSE");
    expect((await f.post("/v1/trade/move-stop", moveStop({ expectedStopPrice: 19940 }))).error.code).toBe("STOP_CHANGED");
    expect((await f.post("/v1/trade/move-stop", moveStop({ expectedStopPrice: undefined }))).error.details.field).toBe("expectedStopPrice");
    f.bridge.book.place({ account: "Sim101", instrument: INSTRUMENT, name: "Second", action: "Sell", type: "StopMarket", qty: 2, stopPrice: 19900 });
    expect((await f.post("/v1/trade/move-stop", moveStop())).error.code).toBe("STOP_AMBIGUOUS");
    const byId = await f.post("/v1/trade/move-stop", moveStop({ orderId: "ord-0003", expectedStopPrice: 19900, to: { price: 19910 } }));
    expect(byId.data).toMatchObject({ state: "completed", refs: { orderIds: ["ord-0003"] } });
    await f.close();
    f = await openFake(defaultWorld((w: any) => (w.orders = [])));
    expect((await f.post("/v1/trade/move-stop", moveStop())).error.code).toBe("STOP_MISSING");
  });

  test("createIfMissing places one stop for the whole position; a rejected stop leaves the position without one", async () => {
    f = await openFake(defaultWorld((w: any) => (w.orders = [])));
    const r = await f.post("/v1/trade/move-stop", moveStop({ createIfMissing: true, expectedStopPrice: undefined, to: { price: 19950 } }));
    expect(r.data).toMatchObject({ state: "completed", before: { stopPrice: null }, after: { stopPrice: 19950, direction: "created" }, stop: { qty: 2, price: 19950 } });
    await f.close();
    f = await openFake(defaultWorld((w: any) => { w.orders = []; w.faults.rejectStop = true; }));
    const bad = await f.post("/v1/trade/move-stop", moveStop({ createIfMissing: true, expectedStopPrice: undefined }));
    expect(bad.data).toMatchObject({ state: "rejected", reason: { code: "STOP_REJECTED" } });
    expect(await working()).toHaveLength(0);
  });

  test("a rejected change leaves the stop where it was", async () => {
    f = await openFake(defaultWorld((w: any) => (w.faults.rejectChange = true)));
    const r = await f.post("/v1/trade/move-stop", moveStop());
    expect(r.data).toMatchObject({ state: "rejected", reason: { code: "CHANGE_REJECTED" }, after: { stopPrice: 19950 } });
    expect((await working())[0].stopPrice).toBe(19950);
  });
});

function planDraft(over: Record<string, unknown> = {}): Record<string, unknown> {
  return {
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
    ...over,
  };
}

describe("arm_plan and reject_draft", () => {
  test("arm: the same code path as Approve, armedBy agent, completed means armed; nothing is filled", async () => {
    f = await openFake(flatWorld());
    const d = (await f.post("/v1/plans", planDraft())).data.plan;
    const body = { requestId: rid("arm"), account: "Sim101", revision: d.revision, hash: d.hash };
    const r = await f.post(`/v1/plans/${d.planId}/arm`, body);
    expect(r.data).toMatchObject({ action: "arm_plan", state: "completed", final: true, sent: "yes", refs: { planId: d.planId }, after: { planState: "armed" } });
    expect((await f.get(`/v1/plans/${d.planId}`)).data.plan).toMatchObject({ state: "armed", armedBy: "agent", armedRevision: 1 });
    expect(await orders()).toHaveLength(0);
    expect((await f.post(`/v1/plans/${d.planId}/arm`, body)).data).toMatchObject({ replayed: true });
  });

  test("a changed revision or hash is REVISION_MISMATCH; another account is ACCOUNT_MISMATCH; not a draft is PLAN_NOT_EDITABLE; unknown plan is PLAN_NOT_FOUND", async () => {
    f = await openFake(flatWorld());
    const d = (await f.post("/v1/plans", planDraft())).data.plan;
    const arm = (over: Record<string, unknown>) => f.post(`/v1/plans/${d.planId}/arm`, { requestId: rid("arm"), account: "Sim101", revision: d.revision, hash: d.hash, ...over });
    expect((await arm({ hash: "000000000000" })).error.code).toBe("REVISION_MISMATCH");
    expect((await arm({ revision: 2 })).error.code).toBe("REVISION_MISMATCH");
    expect((await arm({ account: "LIVE-TEST" })).error.code).toBe("ACCOUNT_MISMATCH");
    expect((await f.post("/v1/plans/p_0099/arm", { requestId: rid("arm"), account: "Sim101", revision: 1, hash: d.hash })).error.code).toBe("PLAN_NOT_FOUND");
    expect((await arm({})).data.state).toBe("completed");
    expect((await arm({})).error.code).toBe("PLAN_NOT_EDITABLE");
  });

  test("Plans off refuses arm; Plan orders on DRY RUN does not: a now-plan runs and ends DRY_RUN_WOULD_ENTER", async () => {
    f = await openFake(flatWorld());
    const a = (await f.post("/v1/plans", planDraft())).data.plan;
    f.bridge.switches.plans = false;
    expect((await f.post(`/v1/plans/${a.planId}/arm`, { requestId: rid("arm"), account: "Sim101", revision: 1, hash: a.hash })).error.code).toBe("PLANS_OFF");
    f.bridge.switches.plans = true;
    f.bridge.switches.orders = "dry";
    const now = (await f.post("/v1/plans", planDraft({ name: "now", trigger: { condition: { now: true } } }))).data.plan;
    const r = await f.post(`/v1/plans/${now.planId}/arm`, { requestId: rid("arm"), account: "Sim101", revision: 1, hash: now.hash });
    expect(r.data).toMatchObject({ state: "completed", warnings: ["DRY_RUN_WOULD_ENTER"] });
    expect((await f.get(`/v1/plans/${now.planId}`)).data.plan).toMatchObject({ state: "cancelled", stateReason: "DRY_RUN_WOULD_ENTER" });
    expect(await orders()).toHaveLength(0);
  });

  test("a now-plan the agent drafted and armed enters through the same engine as enter_position (risk sizing, the plan's maxQty)", async () => {
    f = await openFake(flatWorld((w) => (w.settings.maxQtyCeiling = 3)));
    const now = (await f.post("/v1/plans", planDraft({ maxQty: 3, trigger: { condition: { now: true } } }))).data.plan;
    const r = await f.post(`/v1/plans/${now.planId}/arm`, { requestId: rid("arm"), account: "Sim101", revision: 1, hash: now.hash });
    expect(r.data).toMatchObject({ action: "arm_plan", state: "completed", fill: { requestedQty: 3, filledQty: 3 }, warnings: [], stop: { price: 19990, qty: 3 } });
  });

  test("A-16: arm_plan refuses a plan whose own maxQty is above the ceiling (never cut); a management plan has none and is not refused", async () => {
    f = await openFake(flatWorld((w) => (w.settings.maxQtyCeiling = 3)));
    const big = (await f.post("/v1/plans", planDraft({ maxQty: 5 }))).data.plan; // an entry waiting for a bar close
    const body = { requestId: rid("arm"), account: "Sim101", revision: 1, hash: big.hash };
    const r = await f.post(`/v1/plans/${big.planId}/arm`, body);
    expect(r.status).toBe(422);
    expect(r.error.code).toBe("QTY_ABOVE_CEILING");
    expect(r.error.message).toContain("The plan's own maxQty is 5, and the contract ceiling is 3");
    expect(r.error.details).toMatchObject({ requested: 5, ceiling: 3 });
    expect((await f.get(`/v1/plans/${big.planId}`)).data.plan.state).toBe("draft"); // still a draft
    // not used up: the ceiling raised by the trader, the same request goes through
    f.bridge.setCeilingForTest(5);
    const again = await f.post(`/v1/plans/${big.planId}/arm`, body);
    expect(again.status).toBe(200);
    expect(again.data).toMatchObject({ state: "completed", replayed: false });
  });

  test("A-15 for arm_plan: an enter-now draft that fails a trigger-time check is refused before it is armed, and the draft stays a draft", async () => {
    f = await openFake(flatWorld());
    const now = (await f.post("/v1/plans", planDraft({ trigger: { condition: { now: true } }, stop: { type: "price", price: 20010 } }))).data.plan; // a stop above the market, for a long
    const body = { requestId: rid("arm"), account: "Sim101", revision: 1, hash: now.hash };
    const r = await f.post(`/v1/plans/${now.planId}/arm`, body);
    expect(r.status).toBe(409);
    expect(r.error.code).toBe("STOP_WRONG_SIDE");
    expect((await f.get(`/v1/plans/${now.planId}`)).data.plan).toMatchObject({ state: "draft", revision: 1 });
    expect(await orders()).toHaveLength(0);
  });

  test("held plan: arm_plan is the trader's Continue with the same checks (A13 included)", async () => {
    f = await openFake(flatWorld());
    const d = (await f.post("/v1/plans", planDraft())).data.plan;
    f.bridge.plans.armForTest(d.planId);
    f.bridge.plans.moveForTest(d.planId, "held", "DATA_DROPPED");
    const r = await f.post(`/v1/plans/${d.planId}/arm`, { requestId: rid("arm"), account: "Sim101", revision: 1, hash: d.hash });
    expect(r.data.state).toBe("completed");
    expect((await f.get(`/v1/plans/${d.planId}`)).data.plan).toMatchObject({ state: "armed", armedBy: "window" }); // a Continue keeps the arm's own record
  });

  test("reject_draft: a draft ends cancelled REJECTED_BY_AGENT; an armed plan, or an unknown one, is refused", async () => {
    f = await openFake(flatWorld());
    const d = (await f.post("/v1/plans", planDraft())).data.plan;
    const r = await f.post(`/v1/plans/${d.planId}/reject`, {});
    expect(r.data.plan).toMatchObject({ state: "cancelled", stateReason: "REJECTED_BY_AGENT" });
    expect((await f.post(`/v1/plans/${d.planId}/reject`, {})).error.code).toBe("PLAN_NOT_EDITABLE");
    expect((await f.post("/v1/plans/p_0099/reject", {})).error.code).toBe("PLAN_NOT_FOUND");
    expect((await f.post(`/v1/plans/${d.planId}/reject`, { requestId: "x" })).error.code).toBe("INVALID_ARGUMENT");
    const e = (await f.post("/v1/plans", planDraft({ name: "e" }))).data.plan;
    f.bridge.plans.armForTest(e.planId);
    expect((await f.post(`/v1/plans/${e.planId}/reject`, {})).error.code).toBe("PLAN_NOT_EDITABLE");
  });
});

describe("standing conditional exits are manage plans armed through arm_plan (PLANS.md §10)", () => {
  const manage = (over: Record<string, unknown> = {}) => ({
    name: "Out at the band",
    intent: "manage",
    position: { account: "Sim101", instrument: INSTRUMENT },
    hostChartId: "c1",
    expectedPosition: long2,
    rules: [{ exit_all: {}, after: { touch: "at_or_above", level: { indicator: "SampleBand", plot: "Upper" } } }],
    ...over,
  });

  test("armed on his instruction; it exits at the close of the bar whose high reached the level (not before), cancelling the stop", async () => {
    f = await openFake(defaultWorld());
    const d = await f.post("/v1/plans", manage());
    expect(d.status, JSON.stringify(d.error)).toBe(200);
    const id = d.data.plan.planId;
    const armed = await f.post(`/v1/plans/${id}/arm`, { requestId: rid("arm"), account: "Sim101", revision: 1, hash: d.data.plan.hash });
    expect(armed.data.state).toBe("completed");
    expect(f.bridge.feedBarForPlans("c1", { open: 20000, high: 20009.75, low: 19999, close: 20005 })).toEqual([]); // the level is 20010
    expect((await positions()).length).toBe(1);
    expect(f.bridge.feedBarForPlans("c1", { open: 20005, high: 20010, low: 20003, close: 20008 })).toEqual([`EXITED ${id}`]);
    expect(await positions()).toHaveLength(0);
    expect(await working()).toHaveLength(0);
    expect((await f.get(`/v1/plans/${id}`)).data.plan).toMatchObject({ state: "completed", stateReason: "EXITED" });
    const exit = (await orders()).find((o) => o.name === `AB:${id}:X`);
    expect(exit).toMatchObject({ state: "Filled" });
    expect(f.bridge.book.last(INSTRUMENT)).toBe(20008); // a market exit at that bar's close
  });

  test("a short: at_or_below; Trade management on DRY RUN only says it would exit", async () => {
    f = await openFake(defaultWorld((w: any) => {
      w.positions[0].side = "short";
      w.orders[0].action = "BuyToCover";
      w.orders[0].stopPrice = 20050;
    }));
    const d = await f.post("/v1/plans", manage({ expectedPosition: { side: "short", qty: 2 }, rules: [{ exit_all: {}, after: { touch: "at_or_below", level: 19990 } }] }));
    const id = d.data.plan.planId;
    await f.post(`/v1/plans/${id}/arm`, { requestId: rid("arm"), account: "Sim101", revision: 1, hash: d.data.plan.hash });
    f.bridge.switches.manage = "dry";
    expect(f.bridge.feedBarForPlans("c1", { open: 20000, high: 20001, low: 19989, close: 19995 })).toEqual([`WOULD EXIT ${id}`]);
    expect(await positions()).toHaveLength(1);
    f.bridge.switches.manage = "sim";
    expect(f.bridge.feedBarForPlans("c1", { open: 19995, high: 19996, low: 19988, close: 19990 })).toEqual([`EXITED ${id}`]);
  });

  test("while a management plan the bridge armed works the position, a direct stop move, add or trim is MANAGER_BUSY; close and flatten are not", async () => {
    f = await openFake(defaultWorld());
    const d = await f.post("/v1/plans", manage());
    await f.post(`/v1/plans/${d.data.plan.planId}/arm`, { requestId: rid("arm"), account: "Sim101", revision: 1, hash: d.data.plan.hash });
    for (const [path, body] of [
      ["/v1/trade/move-stop", moveStop()],
      ["/v1/trade/scale-in", scaleIn()],
      ["/v1/trade/scale-out", scaleOut()],
    ] as const) {
      const r = await f.post(path, body);
      expect([r.status, r.error.code, r.error.details.planId], path).toEqual([409, "MANAGER_BUSY", d.data.plan.planId]);
    }
    expect((await f.post("/v1/trade/cancel-order", { requestId: rid("canc"), account: "Sim101", orderId: "ord-0001" })).error.code).toBe("MANAGER_BUSY");
    // no manager, no refusal: LIVE-TEST has the same position and stop and no management plan
    expect((await f.post("/v1/trade/move-stop", moveStop({ account: "LIVE-TEST" }))).data.state).toBe("completed");
    expect((await f.post("/v1/trade/close", close())).data.state).toBe("completed");
  });

  test("arming a management plan needs the position (A8) and one manager per account and instrument (A11)", async () => {
    f = await openFake(flatWorld());
    const d = await f.post("/v1/plans", manage());
    const arm = (p: any) => f.post(`/v1/plans/${p.planId}/arm`, { requestId: rid("arm"), account: "Sim101", revision: 1, hash: p.hash });
    expect((await arm(d.data.plan)).error.code).toBe("NO_POSITION");
    f.bridge.book.setPosition("Sim101", INSTRUMENT, "long", 3, 20000);
    expect((await arm(d.data.plan)).error.code).toBe("POSITION_MISMATCH");
    f.bridge.book.setPosition("Sim101", INSTRUMENT, "long", 2, 20000);
    expect((await arm(d.data.plan)).data.state).toBe("completed");
    const d2 = await f.post("/v1/plans", manage({ name: "second" }));
    expect((await arm(d2.data.plan)).error.code).toBe("MANAGER_BUSY");
  });

  test("the gaps answer a clear refusal: a percent pullback is not a plan condition, nothing is drafted", async () => {
    f = await openFake(defaultWorld());
    const r = await f.post("/v1/plans", manage({ rules: [{ exit_all: {}, after: { retrace: 0.1 } }] }));
    expect([r.status, r.error.code]).toEqual([400, "INVALID_ARGUMENT"]);
    expect((await f.get("/v1/plans")).data.plans).toHaveLength(0);
  });
});

describe("Sim101 and LIVE-TEST: the same answer, field by field (spec §7.2)", () => {
  type Step = [string, string, string, (a: string) => unknown];
  const steps: Step[] = [
    ["move stop tighten", "POST", "/v1/trade/move-stop", (a) => moveStop({ account: a, requestId: "matrix-01" })],
    ["move stop loosen refused", "POST", "/v1/trade/move-stop", (a) => moveStop({ account: a, requestId: "matrix-02", to: { price: 19900 }, expectedStopPrice: 19960 })],
    ["move stop loosen allowed", "POST", "/v1/trade/move-stop", (a) => moveStop({ account: a, requestId: "matrix-03", to: { price: 19900 }, expectedStopPrice: 19960, allowLoosen: true })],
    ["scale in", "POST", "/v1/trade/scale-in", (a) => scaleIn({ account: a, requestId: "matrix-04", expectedStopPrice: 19900 })],
    ["scale in stale position", "POST", "/v1/trade/scale-in", (a) => scaleIn({ account: a, requestId: "matrix-05", expectedStopPrice: 19900 })],
    ["scale out", "POST", "/v1/trade/scale-out", (a) => scaleOut({ account: a, requestId: "matrix-06", qty: 2, expectedPosition: { side: "long", qty: 3 } })],
    ["cancel order", "POST", "/v1/trade/cancel-order", (a) => ({ requestId: "matrix-07", account: a, orderId: "ord-0001", expectName: "ForeignStop" })],
    ["close part", "POST", "/v1/trade/close", (a) => close({ account: a, requestId: "matrix-08", qty: 1, expectedPosition: { side: "long", qty: 1 } })],
    ["close all (flat now)", "POST", "/v1/trade/close", (a) => close({ account: a, requestId: "matrix-09", expectedPosition: { side: "long", qty: 1 } })],
    ["enter ticks", "POST", "/v1/trade/enter", (a) => enter({ account: a, requestId: "matrix-10", qty: 2 })],
    ["flatten after the long", "POST", "/v1/trade/flatten", (a) => ({ requestId: "matrix-10b", account: a })],
    ["enter price short", "POST", "/v1/trade/enter", (a) => enter({ account: a, requestId: "matrix-11", side: "short", stop: { type: "price", price: 20010 } })],
    ["flatten", "POST", "/v1/trade/flatten", (a) => ({ requestId: "matrix-12", account: a })],
    ["enter usd", "POST", "/v1/trade/enter", (a) => enter({ account: a, requestId: "matrix-13", qty: 2, stop: { type: "usd", usd: 40 } })],
    ["enter over the ceiling", "POST", "/v1/trade/enter", (a) => enter({ account: a, requestId: "matrix-14", qty: 99 })],
    ["enter wrong side", "POST", "/v1/trade/enter", (a) => enter({ account: a, requestId: "matrix-15", stop: { type: "price", price: 20010 } })],
    ["duplicate", "POST", "/v1/trade/enter", (a) => enter({ account: a, requestId: "matrix-13", qty: 2, stop: { type: "usd", usd: 40 } })],
    ["reuse", "POST", "/v1/trade/close", (a) => close({ account: a, requestId: "matrix-13" })],
    ["result", "GET", "/v1/trade/results/matrix-13", () => undefined],
  ];

  async function run(account: string, tweak: (w: any) => void = () => {}) {
    const fk = await openFake(worldFor(account, tweak));
    f = fk;
    const out: unknown[] = [];
    // switches that make some steps refuse, flipped the same way on both accounts
    for (const [label, method, path, body] of steps) {
      const r = await fk.call(method, path, body(account));
      out.push({ label, status: r.status, ok: r.ok, data: r.data, error: r.error });
    }
    const events = (await fk.get("/v1/events?after=0")).data.events.map((e: any) => ({ type: e.type, data: e.data }));
    const world = { positions: (await fk.get("/v1/positions")).data.positions, orders: (await fk.get("/v1/orders?state=all")).data.orders, plans: (await fk.get("/v1/plans")).data.plans.map((p: any) => ({ ...p })) };
    await fk.close();
    // the plan hash covers the draft, which names the account, so it is the one field that may differ
    return JSON.parse(JSON.stringify({ out, events, world }).replaceAll(account, "ACCOUNT").replace(/"hash":"[0-9a-f]{12}"/g, '"hash":"H"'));
  }

  test("every execution operation: identical on Sim101 and LIVE-TEST", async () => {
    const sim = await run("Sim101");
    const live = await run("LIVE-TEST");
    expect(live).toEqual(sim);
    // the steps really did something: a sanity check that the comparison is not of two empty runs
    const labels = sim.out.filter((o: any) => o.ok && o.data?.state === "completed").map((o: any) => o.label);
    expect(labels).toEqual(expect.arrayContaining(["move stop tighten", "move stop loosen allowed", "scale in", "scale out", "cancel order", "close part", "enter ticks", "enter price short", "flatten", "enter usd"]));
    const refused = sim.out.filter((o: any) => !o.ok).map((o: any) => `${o.label}: ${o.error.code}`);
    expect(refused).toEqual(expect.arrayContaining(["move stop loosen refused: WOULD_LOOSEN_STOP", "enter over the ceiling: QTY_ABOVE_CEILING", "reuse: REQUEST_ID_REUSED"]));
  });

  test("with each rejection fault, the two accounts still answer the same", async () => {
    for (const fault of ["rejectEntry", "rejectStop", "rejectChange", "rejectExit"]) {
      const tweak = (w: any) => (w.faults[fault] = true);
      expect(await run("LIVE-TEST", tweak), fault).toEqual(await run("Sim101", tweak));
    }
  });

  test("with the switches off, the two accounts still answer the same", async () => {
    const tweakA = (w: any) => ((w.settings.switches.orders = "dry"), (w.settings.switches.plans = false));
    expect(await run("LIVE-TEST", tweakA)).toEqual(await run("Sim101", tweakA));
    const tweakB = (w: any) => (w.settings.dailyLoss = [{ account: "Sim101", limitUsd: 1, guard: true, lossUsd: 5 }, { account: "LIVE-TEST", limitUsd: 1, guard: true, lossUsd: 5 }]);
    expect(await run("LIVE-TEST", tweakB)).toEqual(await run("Sim101", tweakB));
  });
});

describe("a foreign-named stop is just a stop (D-069)", () => {
  test("it is moved, resized, cancelled and flattened like any other; no refusal mentions an owner", async () => {
    f = await openFake(defaultWorld());
    for (const name of ["ManualStop", "Stop1", "AB:p_9999:S", "anything at all"]) {
      await f.close();
      f = await openFake(defaultWorld((w: any) => (w.orders[0].name = name)));
      expect((await f.post("/v1/trade/move-stop", moveStop())).data.state, name).toBe("completed");
      expect((await f.post("/v1/trade/scale-out", scaleOut({ expectedPosition: long2 }))).data.state, name).toBe("completed");
      expect((await f.post("/v1/trade/cancel-order", { requestId: rid("canc"), account: "Sim101", orderId: "ord-0001" })).data.state, name).toBe("completed");
      f.bridge.book.place({ account: "Sim101", instrument: INSTRUMENT, name, action: "Sell", type: "StopMarket", qty: 1, stopPrice: 19900 });
      expect((await f.post("/v1/trade/flatten", { requestId: rid("flat"), account: "Sim101" })).data.state, name).toBe("completed");
    }
  });
});
