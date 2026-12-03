// READ-ONLY contract suite for phase 1 (API.md §2–§5.4). Safe to run against a real NinjaTrader on a Sim account.
// It only ever sends GET requests; a test below checks this file for any other method.
import { readFileSync } from "node:fs";
import { afterAll, beforeAll, describe, expect, test } from "vitest";
import { expectEnvelopeOk, expectError, get, openTarget, TIME_WITH_OFFSET, type Target } from "./helpers.js";

let t: Target;
let readyChart: string | undefined;

beforeAll(async () => {
  t = await openTarget();
  // A bridge without /v1/charts yet (501, before T-031) must not fail the whole suite: the chart tests then skip.
  const r = await get(t, "/v1/charts");
  if (r.status === 501) return;
  const charts = expectEnvelopeOk(r).charts as any[];
  readyChart = charts.find((c) => c.helper === "ready")?.chartId;
});

afterAll(async () => {
  await t?.close();
});

describe("status", () => {
  test("status envelope and version", async () => {
    const d = expectEnvelopeOk(await get(t, "/v1/status"));
    expect(d.apiVersion.split(".")[0]).toBe("1");
    expect(d.startedAt).toMatch(TIME_WITH_OFFSET);
    for (const c of d.connections) expect(Object.keys(c).sort()).toEqual(["name", "status"]);
    for (const k of ["barsRequest", "screenshot", "indicatorParameter", "indicatorVisibility", "chartPeriod", "chartTemplate"])
      expect(typeof d.features[k]).toBe("boolean");
  });

  test("status without token → 401", async () => {
    expectError(await get(t, "/v1/status", { Authorization: undefined }), 401, "UNAUTHORIZED");
  });

  test("status with wrong token → 401", async () => {
    expectError(await get(t, "/v1/status", { Authorization: "Bearer wrong" }), 401, "UNAUTHORIZED");
  });

  test("status with Origin → 403", async () => {
    expectError(await get(t, "/v1/status", { Origin: "http://example.com" }), 403, "FORBIDDEN_ORIGIN");
  });

  test("unknown route → 404 NOT_FOUND", async () => {
    expectError(await get(t, "/v1/nope"), 404, "NOT_FOUND");
  });
});

describe("charts", () => {
  test("charts fields and types", async () => {
    const d = expectEnvelopeOk(await get(t, "/v1/charts"));
    for (const c of d.charts) {
      expect(c.chartId).toMatch(/^c\d+$/);
      expect(["ready", "loading", "missing"]).toContain(c.helper);
      expect(typeof c.instrument).toBe("string");
      expect(c.periodText).toBe(`${c.period.value} ${c.period.type}`);
      expect(typeof c.tickSize).toBe("number");
      if (c.lastBarTime !== null) expect(c.lastBarTime).toMatch(TIME_WITH_OFFSET);
    }
  });
});

describe("chart state", () => {
  test("chart state: indicators have ids i<n>", async () => {
    if (!readyChart) return;
    const d = expectEnvelopeOk(await get(t, `/v1/charts/${readyChart}`));
    expect(d.chart.chartId).toBe(readyChart);
    for (const i of d.indicators) {
      expect(i.indicatorId).toMatch(/^i\d+$/);
      for (const p of i.parameters) expect(["int", "double", "bool", "string", "enum", "other"]).toContain(p.type);
    }
    for (const k of ["agent", "manual", "indicator"]) expect(typeof d.drawings[k]).toBe("number");
  });

  test("chart state: unknown chart → 404", async () => {
    expectError(await get(t, "/v1/charts/c999999"), 404, "CHART_NOT_FOUND");
  });
});

describe("bars", () => {
  test("bars count=5: ≤ 5 rows, ascending, times with offset", async () => {
    if (!readyChart) return;
    const d = expectEnvelopeOk(await get(t, `/v1/charts/${readyChart}/bars?count=5`));
    expect(d.columns).toEqual(["t", "o", "h", "l", "c", "v"]);
    expect(d.bars.length).toBeLessThanOrEqual(5);
    let prev = 0;
    for (const row of d.bars) {
      expect(row[0]).toMatch(TIME_WITH_OFFSET);
      const ms = Date.parse(row[0]);
      expect(ms).toBeGreaterThan(prev);
      prev = ms;
      expect(row[2]).toBeGreaterThanOrEqual(row[3]);
    }
  });

  test("bars count=2001 → 422 LIMIT_EXCEEDED", async () => {
    if (!readyChart) return;
    expectError(await get(t, `/v1/charts/${readyChart}/bars?count=2001`), 422, "LIMIT_EXCEEDED");
  });
});

describe("indicators", () => {
  test("indicator values aligned with times", async () => {
    if (!readyChart) return;
    const d = expectEnvelopeOk(await get(t, `/v1/charts/${readyChart}/indicators/values?count=3`));
    expect(d.times.length).toBeLessThanOrEqual(3);
    for (const i of d.indicators) for (const p of i.plots) expect(p.values.length).toBe(d.times.length);
  });
});

describe("screenshot", () => {
  test("screenshot decodes as PNG", async () => {
    if (!readyChart) return;
    const status = expectEnvelopeOk(await get(t, "/v1/status"));
    if (!status.features.screenshot) return expectError(await get(t, `/v1/charts/${readyChart}/screenshot?maxWidth=800`), 501, "UNSUPPORTED");
    // Only a chart on screen can be captured (D-030): each ready chart gives a PNG or CHART_NOT_VISIBLE; at least one is on screen.
    const charts = (expectEnvelopeOk(await get(t, "/v1/charts")).charts as any[]).filter((c) => c.helper === "ready");
    let pngs = 0;
    for (const c of charts) {
      const r = await get(t, `/v1/charts/${c.chartId}/screenshot?maxWidth=800`);
      if (r.status === 409) {
        expectError(r, 409, "CHART_NOT_VISIBLE");
        continue;
      }
      const d = expectEnvelopeOk(r);
      expect(d.mime).toBe("image/png");
      expect([...Buffer.from(d.base64, "base64").subarray(0, 8)]).toEqual([0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a]);
      pngs++;
    }
    expect(pngs).toBeGreaterThan(0);
  });
});

describe("instrument", () => {
  test("instrument of the first chart", async () => {
    const charts = expectEnvelopeOk(await get(t, "/v1/charts")).charts;
    if (!charts.length) return;
    const d = expectEnvelopeOk(await get(t, `/v1/instruments/${encodeURIComponent(charts[0].instrument)}`));
    expect(d.fullName).toBe(charts[0].instrument);
    expect(d.tickSize).toBeGreaterThan(0);
    expect(d.pointValue).toBeGreaterThan(0);
  });

  test("instrument: unknown → 404", async () => {
    expectError(await get(t, "/v1/instruments/NOPE%2099-99"), 404, "INSTRUMENT_NOT_FOUND");
  });
});

describe("account", () => {
  test("account kinds are sim or live", async () => {
    const d = expectEnvelopeOk(await get(t, "/v1/accounts"));
    for (const a of d.accounts) {
      expect(["sim", "live"]).toContain(a.kind);
      expect(typeof a.settling).toBe("boolean");
    }
  });

  test("account positions have sides and qty", async () => {
    const d = expectEnvelopeOk(await get(t, "/v1/positions"));
    for (const p of d.positions) {
      expect(["long", "short"]).toContain(p.side);
      expect(p.qty).toBeGreaterThan(0);
    }
  });

  test("account orders: no plan origin without plans", async () => {
    const st = expectEnvelopeOk(await get(t, "/v1/status"));
    const d = expectEnvelopeOk(await get(t, "/v1/orders"));
    if (st.plans.draft + st.plans.armed === 0) for (const o of d.orders) expect(String(o.origin)).not.toMatch(/^plan:/);
  });

  test("account risk numbers are finite", async () => {
    const d = expectEnvelopeOk(await get(t, "/v1/risk"));
    for (const r of d.risk) {
      expect(Number.isFinite(r.riskToStops)).toBe(true);
      expect(r.protectedQty + r.unprotectedQty).toBe(r.qty);
    }
  });

  test("account: unknown account → 404", async () => {
    expectError(await get(t, "/v1/positions?account=NO_SUCH_ACCOUNT"), 404, "ACCOUNT_NOT_FOUND");
  });
});

describe("events", () => {
  test("events without after returns next", async () => {
    const d = expectEnvelopeOk(await get(t, "/v1/events"));
    expect(Number.isInteger(d.next)).toBe(true);
    expect(d.events).toEqual([]);
  });

  test("events waitMs=1000 returns within 6 s", async () => {
    const next = expectEnvelopeOk(await get(t, "/v1/events")).next;
    const r = await get(t, `/v1/events?after=${next}&types=connection.changed&waitMs=1000`);
    expectEnvelopeOk(r);
    expect(r.ms).toBeLessThan(6000);
  });

  test("events: a cursor from an earlier bridge is a gap, answered at once", async () => {
    const r = await get(t, "/v1/events?after=999999999&waitMs=5000");
    const d = expectEnvelopeOk(r);
    expect(d.gap).toBe(true);
    expect(d.events).toEqual([]);
    expect(d.next).toBeLessThan(999999999);
    expect(r.ms).toBeLessThan(2000);
  });

  test("events waitMs out of range → 400", async () => {
    expectError(await get(t, "/v1/events?after=0&waitMs=70000"), 400, "INVALID_ARGUMENT");
  });
});

describe("read-only guarantee", () => {
  test("this suite never sends anything but GET", () => {
    const src = readFileSync(new URL(import.meta.url), "utf8");
    const code = src.split("\n").filter((l) => !l.trimStart().startsWith("//")).join("\n");
    expect(code).not.toMatch(/method:\s*["'](POST|PUT|PATCH|DELETE)["']/);
    expect(code).not.toMatch(/\b(post|put|patch|del)\s*\(/i);
  });
});
