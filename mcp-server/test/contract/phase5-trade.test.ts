import { mkdtempSync, readFileSync, rmSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { afterAll, beforeAll, describe, expect, test } from "vitest";
import { readSession } from "../../src/bridge/session.js";
import { FakeBridge } from "../../src/fake/server.js";
import { expectEnvelopeOk, expectError, get, openTarget, send, type Target } from "./helpers.js";

/**
 * Phase 5, the execution routes (API.md §5.11, DRAFT D-062 to D-069, WP-B1). These routes can place, change and cancel orders, so this suite
 * **never sends one to a real bridge**: the write tests run only with CONTRACT_USE_FAKE=1 and CONTRACT_ALLOW_WRITES=1, against an in-process fake
 * with the default world (shared/vectors/world/default.json), never against the target that phase1 to phase4 use. Against a real bridge the one
 * check is a read: the result of a request id that was never sent is 404 (`NOT_FOUND` before WP-B3 builds the route, `REQUEST_NOT_FOUND` after; 501 on the fake without a world).
 */
const USE_FAKE = process.env.CONTRACT_USE_FAKE === "1";
const WRITES = process.env.CONTRACT_ALLOW_WRITES === "1";
const w = USE_FAKE && WRITES ? describe : describe.skip;

const ACTION_KEYS = ["requestId", "actionId", "action", "state", "final", "sent", "replayed", "account", "instrument", "refs", "fill", "stop", "before", "after", "reason", "warnings", "observedAt"];
const STATES = ["requested", "accepted", "pending", "completed", "rejected", "unknown"];

describe("phase5 on any bridge: reads only", () => {
  test("phase5: the result of a request id that was never sent is a 404 envelope", async () => {
    const t: Target = await openTarget();
    try {
      const r = await get(t, "/v1/trade/results/contract-never-sent");
      expect(r.body.ok).toBe(false);
      // 404 on a bridge before WP-B3 (no route) or after it (no such request); 501 on the fake bridge without a world
      expect([[404, "NOT_FOUND"], [404, "REQUEST_NOT_FOUND"], [501, "UNSUPPORTED"]]).toContainEqual([r.status, r.body.error.code]);
    } finally {
      await t.close();
    }
  });
});

let fake: FakeBridge;
let target: Target;
let oldDir: string | undefined;
let dir: string;

beforeAll(async () => {
  if (!(USE_FAKE && WRITES)) return;
  oldDir = process.env.NT8BRIDGE_DIR;
  dir = mkdtempSync(join(tmpdir(), "nt8bridge-contract5-"));
  process.env.NT8BRIDGE_DIR = dir;
  const world = JSON.parse(readFileSync(join(import.meta.dirname, "..", "..", "..", "shared", "vectors", "world", "default.json"), "utf8"));
  fake = new FakeBridge({ port: 0, world });
  await fake.start();
  target = { session: readSession(), fake, close: async () => {} };
});

afterAll(async () => {
  if (!(USE_FAKE && WRITES)) return;
  await fake.close();
  if (oldDir === undefined) delete process.env.NT8BRIDGE_DIR;
  else process.env.NT8BRIDGE_DIR = oldDir;
  rmSync(dir, { recursive: true, force: true });
});

const draft = (over: Record<string, unknown> = {}) => ({
  name: "contract draft",
  account: "Sim101",
  instrument: "MNQ 12-26",
  hostChartId: "c1",
  intent: "entry",
  side: "long",
  expectedPosition: { side: "flat" },
  trigger: { condition: { close: "above", level: 20400 } },
  entry: { type: "market" },
  stop: { type: "price", price: 19990 },
  sizing: { mode: "risk", riskUsd: 100 },
  maxRiskUsd: 100,
  maxQty: 5,
  ...over,
});

w("phase5 execution routes (against the in-process fake only)", () => {
  test("phase5: arm is a route; the answer is an ActionResult in the documented key order", async () => {
    const d = expectEnvelopeOk(await send(target, "POST", "/v1/plans", draft())).plan;
    const r = await send(target, "POST", `/v1/plans/${d.planId}/arm`, { requestId: "contract-arm-0001", account: "Sim101", revision: d.revision, hash: d.hash });
    const a = expectEnvelopeOk(r);
    expect(Object.keys(a)).toEqual(ACTION_KEYS);
    expect(a).toMatchObject({ action: "arm_plan", state: "completed", final: true, sent: "yes", replayed: false, refs: { planId: d.planId } });
    expect(STATES).toContain(a.state);
    expect(expectEnvelopeOk(await get(target, `/v1/plans/${d.planId}`)).plan).toMatchObject({ state: "armed", armedBy: "agent" });
    await send(target, "POST", `/v1/plans/${d.planId}/disarm`, {});
  });

  test("phase5: continue, trigger and resume still do not exist", async () => {
    const d = expectEnvelopeOk(await send(target, "POST", "/v1/plans", draft({ name: "no verbs" }))).plan;
    for (const verb of ["continue", "trigger", "resume"]) expectError(await send(target, "POST", `/v1/plans/${d.planId}/${verb}`, {}), 404, "NOT_FOUND");
    await send(target, "DELETE", `/v1/plans/${d.planId}`);
  });

  test("phase5: reject ends a draft cancelled REJECTED_BY_AGENT; it is not a delete and not a disarm", async () => {
    const d = expectEnvelopeOk(await send(target, "POST", "/v1/plans", draft({ name: "to reject" }))).plan;
    const p = expectEnvelopeOk(await send(target, "POST", `/v1/plans/${d.planId}/reject`, {})).plan;
    expect(p).toMatchObject({ state: "cancelled", stateReason: "REJECTED_BY_AGENT" });
    expectError(await send(target, "POST", `/v1/plans/${d.planId}/reject`, {}), 409, "PLAN_NOT_EDITABLE");
    expect(expectEnvelopeOk(await get(target, `/v1/plans/${d.planId}`)).plan.state).toBe("cancelled");
  });

  test("phase5: a duplicate request id is one action; another body is REQUEST_ID_REUSED; the result is readable by its id", async () => {
    const body = { requestId: "contract-move-0001", account: "Sim101", instrument: "MNQ 12-26", expectedPosition: { side: "long", qty: 2 }, to: { price: 19960 }, expectedStopPrice: 19950 };
    const a = expectEnvelopeOk(await send(target, "POST", "/v1/trade/move-stop", body));
    expect(Object.keys(a)).toEqual(ACTION_KEYS);
    expect(a).toMatchObject({ state: "completed", replayed: false, after: { stopPrice: 19960, direction: "tighten" } });
    expect(expectEnvelopeOk(await send(target, "POST", "/v1/trade/move-stop", body))).toMatchObject({ replayed: true, actionId: a.actionId });
    expectError(await send(target, "POST", "/v1/trade/move-stop", { ...body, to: { price: 19970 }, expectedStopPrice: 19960 }), 409, "REQUEST_ID_REUSED");
    expect(expectEnvelopeOk(await get(target, "/v1/trade/results/contract-move-0001")).actionId).toBe(a.actionId);
    expectError(await get(target, "/v1/trade/results/contract-unknown-0001"), 404, "REQUEST_NOT_FOUND");
  });

  test("phase5: an entry needs a stop and one of qty or riskUsd; a refusal before sending is an error envelope and writes nothing", async () => {
    const bad = { requestId: "contract-enter-bad1", account: "Sim101", instrument: "MNQ 12-26", hostChartId: "c1", side: "long", qty: 1 };
    expectError(await send(target, "POST", "/v1/trade/enter", bad), 400, "INVALID_ARGUMENT");
    const orders = expectEnvelopeOk(await get(target, "/v1/orders?account=Sim101")).orders as any[];
    expect(orders.filter((o) => o.name.startsWith("AB:"))).toEqual([]);
  });

  test("phase5: the ceiling refuses (never cuts), the same answer for the Sim and the live-kind account", async () => {
    for (const account of ["Sim101", "LIVE-TEST"]) {
      const r = await send(target, "POST", "/v1/trade/scale-in", { requestId: `contract-ceil-${account}`, account, instrument: "MNQ 12-26", qty: 50, expectedPosition: { side: "long", qty: 2 }, expectedStopPrice: 19950 });
      expectError(r, 422, "QTY_ABOVE_CEILING");
      expect(r.body.error.details).toMatchObject({ requested: 50, ceiling: 10 });
    }
  });

  test("phase5: a notice is silent display; a text that breaks Kaze's rules is refused", async () => {
    expect(expectEnvelopeOk(await send(target, "POST", "/v1/notices", { text: "Price reached the average price." }))).toEqual({ shown: true, surfaces: ["window", "float"], expiresInMs: 8000 });
    expectError(await send(target, "POST", "/v1/notices", { text: "Price reached VWAP." }), 400, "INVALID_ARGUMENT");
  });
});
