import { existsSync, readFileSync } from "node:fs";
import { join } from "node:path";
import { afterEach, beforeEach, describe, expect, test } from "vitest";
import { FakeBridge } from "../../src/fake/server.js";
import { tempBridgeDir, VECTORS } from "./helpers.js";

let env: { dir: string; cleanup: () => void };
let bridge: FakeBridge;

const goldenFile = (n: string) => JSON.parse(readFileSync(join(VECTORS, "wire", `${n}.json`), "utf8"));

async function get(path: string, headers: Record<string, string> = {}) {
  const r = await fetch(`http://127.0.0.1:${bridge.port}${path}`, { headers: { Authorization: `Bearer ${bridge.token}`, ...headers } });
  return { status: r.status, body: (await r.json()) as any };
}

beforeEach(async () => {
  env = tempBridgeDir();
  bridge = new FakeBridge({ port: 0 });
  await bridge.start();
});

afterEach(async () => {
  await bridge.close();
  env.cleanup();
});

describe("fake bridge, phase 1", () => {
  test.each([
    ["/v1/status", "status"],
    ["/v1/charts", "charts"],
    ["/v1/charts/c1", "chart"],
    ["/v1/charts/c1/bars", "bars"],
    ["/v1/charts/c1/indicators/values?count=500", "indicator-values"],
    ["/v1/charts/c1/screenshot", "screenshot"],
    ["/v1/bars?instrument=MNQ%2012-26&period=5%20Minute", "bars-request"],
    ["/v1/instruments/MNQ%2012-26", "instrument"],
    ["/v1/accounts", "accounts"],
    ["/v1/positions", "positions"],
    ["/v1/orders", "orders"],
    ["/v1/risk", "risk"],
  ])("%s equals golden %s", async (path, name) => {
    const r = await get(path);
    expect(r.status).toBe(200);
    expect(r.body.ok).toBe(true);
    expect(r.body.data).toEqual(goldenFile(name));
    expect(r.body.meta.apiVersion).toBe("1.0");
  });

  test("events: seeded with the golden events", async () => {
    const r = await get("/v1/events?after=0");
    expect(r.body.data.events.map((e: any) => ({ seq: e.seq, type: e.type }))).toEqual(
      goldenFile("events").events.map((e: any) => ({ seq: e.seq, type: e.type })),
    );
  });

  test("c4 has no helper → 409 HELPER_MISSING", async () => {
    const r = await get("/v1/charts/c4/bars");
    expect(r.status).toBe(409);
    expect(r.body.error.code).toBe("HELPER_MISSING");
  });

  test("unknown chart → 404 CHART_NOT_FOUND", async () => {
    expect((await get("/v1/charts/c9")).body.error.code).toBe("CHART_NOT_FOUND");
  });

  test("count and slicing", async () => {
    const r = await get("/v1/charts/c2/bars?count=5");
    expect(r.body.data.bars).toHaveLength(5);
    expect(r.body.data.chartId).toBe("c2");
    expect(r.body.data.period).toEqual({ type: "Minute", value: 5 });
    expect((await get("/v1/charts/c1/bars?count=2001")).status).toBe(422);
    expect((await get("/v1/charts/c1/indicators/values")).body.data.times).toHaveLength(1);
  });

  test("Origin → 403", async () => {
    const r = await get("/v1/status", { Origin: "http://example.com" });
    expect(r.status).toBe(403);
    expect(r.body.error.code).toBe("FORBIDDEN_ORIGIN");
  });

  test("wrong token → 401", async () => {
    const r = await fetch(`http://127.0.0.1:${bridge.port}/v1/status`, { headers: { Authorization: "Bearer nope" } });
    expect(r.status).toBe(401);
  });

  test("settings routes answer 501 UNSUPPORTED until the owner picks an allow-list (T-055)", async () => {
    const r = await fetch(`http://127.0.0.1:${bridge.port}/v1/settings/proposals`, {
      method: "POST",
      headers: { Authorization: `Bearer ${bridge.token}` },
      body: "{}",
    });
    expect(r.status).toBe(501);
    expect((await r.json()).error.code).toBe("UNSUPPORTED");
  });

  test("session file exists while running and is gone after close", async () => {
    const f = join(env.dir, "session.json");
    expect(existsSync(f)).toBe(true);
    expect(JSON.parse(readFileSync(f, "utf8")).port).toBe(bridge.port);
    await bridge.close();
    expect(existsSync(f)).toBe(false);
  });

  test("events long-poll returns when an event is emitted", async () => {
    const start = (await get("/v1/events")).body.data.next;
    const t0 = Date.now();
    setTimeout(() => bridge.state.emit("bar.closed", { chartId: "c1" }), 300);
    const r = await get(`/v1/events?after=${start}&types=bar.closed&waitMs=5000`);
    expect(r.body.data.events).toHaveLength(1);
    expect(Date.now() - t0).toBeLessThan(2000);
  });
});
