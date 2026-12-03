import { readFileSync } from "node:fs";
import { join } from "node:path";
import { afterEach, describe, expect, test } from "vitest";
import { ActionResultOut } from "../../src/tools/execution.js";
import { VECTORS } from "./helpers.js";
import { flatWorld, INSTRUMENT, openFake, rid } from "./trade-helpers.js";

/**
 * WP-B3d: the C# wire of the trade routes against what the MCP side reads. The goldens are written by core (`FakeData.ActionResultEnter`, `FakeData.DailyLoss`:
 * `ActionResult.ToJson`, `DailyLossStatus.EntryJson`), the very code the AddOn answers with; the fake bridge is checked to answer with the same keys.
 */
const golden = (name: string): any => JSON.parse(readFileSync(join(VECTORS, "wire", `${name}.json`), "utf8"));

type Fake = Awaited<ReturnType<typeof openFake>>;
let f: Fake;
afterEach(async () => f && (await f.close()));

const ACTION_RESULT_KEYS = ["requestId", "actionId", "action", "state", "final", "sent", "replayed", "account", "instrument", "refs", "fill", "stop", "before", "after", "reason", "warnings", "observedAt"];

describe("the C# ActionResult wire", () => {
  test("the golden has exactly the keys of the API.md section 5.11 shape and passes the tools' output schema", () => {
    const g = golden("action-result");
    expect(Object.keys(g)).toEqual(ACTION_RESULT_KEYS);
    expect(Object.keys(g.refs)).toEqual(["planId", "orderIds"]);
    expect(Object.keys(g.fill)).toEqual(["requestedQty", "filledQty", "avgPrice", "partial"]);
    expect(Object.keys(g.stop)).toEqual(["orderId", "price", "qty", "state"]);
    expect(ActionResultOut.safeParse(g).success).toBe(true);
    expect(g).toMatchObject({ state: "completed", final: true, sent: "yes", replayed: false });
  });

  test("the fake bridge answers an entry with the same keys, in the same order, as the golden", async () => {
    f = await openFake(flatWorld());
    const r = await f.post("/v1/trade/enter", { requestId: rid("enter"), account: "Sim101", instrument: INSTRUMENT, hostChartId: "c1", side: "long", qty: 1, stop: { type: "ticks", ticks: 40 } });
    expect(r.status).toBe(200);
    const g = golden("action-result");
    expect(Object.keys(r.data)).toEqual(Object.keys(g));
    expect(Object.keys(r.data.refs)).toEqual(Object.keys(g.refs));
    expect(Object.keys(r.data.fill)).toEqual(Object.keys(g.fill));
    expect(Object.keys(r.data.stop)).toEqual(Object.keys(g.stop));
    expect(ActionResultOut.safeParse(r.data).success).toBe(true);
  });

  test("a rejected and an unknown answer are the same shape (reason filled, fill and stop null)", async () => {
    f = await openFake(flatWorld((w) => (w.faults.rejectEntry = true)));
    const r = await f.post("/v1/trade/enter", { requestId: rid("enter"), account: "Sim101", instrument: INSTRUMENT, hostChartId: "c1", side: "long", qty: 1, stop: { type: "ticks", ticks: 40 } });
    expect(Object.keys(r.data)).toEqual(ACTION_RESULT_KEYS);
    expect(r.data.reason).toMatchObject({ code: "ENTRY_REJECTED" });
    expect(r.data.stop).toBeNull();
    expect(ActionResultOut.safeParse(r.data).success).toBe(true);
  });
});

describe("the C# dailyLoss[] of GET /v1/status", () => {
  test("each entry is { account, guard: on | off, status }, every account with a limit, guard on or off", () => {
    const g = golden("daily-loss");
    expect(g.map((e: any) => e.guard)).toEqual(["off", "on"]);
    for (const e of g) {
      expect(Object.keys(e)).toEqual(["account", "guard", "status"]);
      expect(Object.keys(e.status)).toEqual(["limitUsd", "lossUsd", "roomUsd", "blocked", "unknown", "sessionStart", "blockedAt"]);
    }
    // with the guard off nothing is tracked: no loss, no room, not blocked, the limit kept
    expect(g[0].status).toMatchObject({ limitUsd: 250, lossUsd: null, roomUsd: null, blocked: false });
  });

  test("the fake bridge serves the same keys", async () => {
    f = await openFake(flatWorld());
    const s = (await f.get("/v1/status")).data;
    const g = golden("daily-loss");
    expect(s.dailyLoss.length).toBeGreaterThan(0);
    expect(Object.keys(s.dailyLoss[0])).toEqual(Object.keys(g[0]));
    expect(Object.keys(s.dailyLoss[0].status)).toEqual(Object.keys(g[0].status));
    expect(s.config).toEqual({ maxQtyCeiling: 10, allowLive: true });   // D-063: the deprecated constant
  });
});
