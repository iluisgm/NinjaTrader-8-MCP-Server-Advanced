import { readFileSync } from "node:fs";
import { afterEach, describe, expect, test } from "vitest";
import { originOf } from "../../src/fake/book.js";
import { defaultWorld, flatWorld, INSTRUMENT, openFake, rid } from "./trade-helpers.js";

// C# OrderOriginTests loads this same table. It stays test-only, outside the shipped wire vectors.
const cases = JSON.parse(readFileSync(new URL("../../../core/tests/Orders/order-origin-cases.json", import.meta.url), "utf8")) as Array<{
  name: string | null;
  origin: string;
}>;

describe("order origin parity with the C# core", () => {
  test.each(cases)("$name -> $origin", ({ name, origin }) => {
    expect(originOf(name)).toBe(origin);
  });
});

let f: Awaited<ReturnType<typeof openFake>> | undefined;
afterEach(async () => {
  await f?.close();
  f = undefined;
});

describe("origin labels on the fake bridge wire", () => {
  test("plan entry/stop order reads and fill/order-change events identify the plan", async () => {
    f = await openFake(flatWorld());
    const result = await f.post("/v1/trade/enter", {
      requestId: rid("origin-entry"), account: "Sim101", instrument: INSTRUMENT,
      hostChartId: "c1", side: "long", qty: 1, stop: { type: "ticks", ticks: 40 },
    });
    expect(result.status).toBe(200);
    expect(result.data.state).toBe("completed");
    const planId: string = result.data.refs.planId;
    const origin = `plan:${planId}`;
    const orders = (await f.get("/v1/orders?state=all")).data.orders;
    expect(orders).toEqual([
      expect.objectContaining({ name: `AB:${planId}:E`, origin, state: "Filled" }),
      expect.objectContaining({ name: `AB:${planId}:S`, origin, state: "Working" }),
    ]);
    const events = (await f.get("/v1/events?after=0&types=execution,order.changed")).data.events;
    expect(events.filter((e: any) => e.type === "execution")).toEqual([
      expect.objectContaining({ data: expect.objectContaining({ orderId: orders[0].orderId, origin }) }),
    ]);
    expect(events.filter((e: any) => e.type === "order.changed").length).toBeGreaterThan(0);
    for (const event of events) expect(event.data.origin).toBe(origin);
  });

  test("a direct-action exit stays unknown on order reads and fill events", async () => {
    f = await openFake(defaultWorld());
    const result = await f.post("/v1/trade/close", {
      requestId: rid("origin-close"), account: "Sim101", instrument: INSTRUMENT,
      expectedPosition: { side: "long", qty: 2 },
    });
    expect(result.status).toBe(200);
    expect(result.data.state).toBe("completed");
    const name = `AB:${result.data.actionId}:X`;
    const orders = (await f.get("/v1/orders?state=all")).data.orders;
    const exit = orders.find((o: any) => o.name === name);
    expect(exit).toMatchObject({ origin: "unknown", state: "Filled" });
    const events = (await f.get("/v1/events?after=0&types=execution")).data.events;
    expect(events).toEqual([
      expect.objectContaining({ data: expect.objectContaining({ orderId: exit.orderId, origin: "unknown" }) }),
    ]);
  });
});
