import { readdirSync, readFileSync } from "node:fs";
import { join } from "node:path";
import { afterEach, describe, expect, test } from "vitest";
import { parseWorld, WorldError } from "../../src/fake/world.js";
import { VECTORS } from "./helpers.js";
import { defaultWorld, flatWorld, INSTRUMENT, openFake } from "./trade-helpers.js";

/** WP-B1 (DRAFT D-062 to D-069, spec §6.1): the fake bridge's world. */

describe("the world file", () => {
  test("the default world parses", () => {
    const w = parseWorld(defaultWorld());
    expect(w.accounts.map((a) => a.name)).toEqual(["Sim101", "LIVE-TEST"]);
    expect(w.accounts.map((a) => a.kind)).toEqual(["sim", "live"]);
    expect(w.settings.maxQtyCeiling).toBe(10);
  });

  test("an unknown key is an error that names it and where", () => {
    const w = defaultWorld();
    w.settings.liveSwitch = true;
    expect(() => parseWorld(w)).toThrow(/unknown key 'liveSwitch' at settings/);
    const w2 = defaultWorld();
    w2.accounts[0].owner = "x";
    expect(() => parseWorld(w2)).toThrow(/unknown key 'owner' at accounts\.0/);
    const w3 = defaultWorld();
    w3.surprise = 1;
    expect(() => parseWorld(w3)).toThrow(WorldError);
    expect(() => parseWorld(w3)).toThrow(/unknown key 'surprise' at \(root\)/);
  });

  test("references are checked: a chart, a position, an order and a daily-loss record must name something that exists", () => {
    const a = defaultWorld();
    a.charts[0].instrument = "NOPE 12-26";
    expect(() => parseWorld(a)).toThrow(/chart c1 shows 'NOPE 12-26'/);
    const b = defaultWorld();
    b.positions[0].account = "Nobody";
    expect(() => parseWorld(b)).toThrow(/names the account 'Nobody'/);
    const c = defaultWorld();
    c.orders[0].instrument = "NOPE 12-26";
    expect(() => parseWorld(c)).toThrow(/names the instrument 'NOPE 12-26'/);
    const d = defaultWorld();
    d.settings.dailyLoss[0].account = "Nobody";
    expect(() => parseWorld(d)).toThrow(/dailyLoss names the account 'Nobody'/);
    const e = defaultWorld();
    e.accounts.push({ ...e.accounts[0] });
    expect(() => parseWorld(e)).toThrow(/two accounts named 'Sim101'/);
  });

  test("a bad value is refused with its path", () => {
    const w = defaultWorld();
    w.settings.maxQtyCeiling = 0;
    expect(() => parseWorld(w)).toThrow(/settings\.maxQtyCeiling/);
    const x = defaultWorld();
    x.accounts[1].kind = "unknown";
    expect(() => parseWorld(x)).toThrow(/accounts\.1\.kind/);
  });

  test("there is no live-switch state anywhere in the schema (the key is refused, D-063)", () => {
    for (const key of ["allowLive", "liveAccounts", "liveSwitch", "unknownKind"]) {
      const w = defaultWorld();
      w.settings[key] = true;
      expect(() => parseWorld(w), key).toThrow(/unknown key/);
    }
  });
});

describe("public-safe scan (Rule 1) of shared/vectors/world", () => {
  const dir = join(VECTORS, "world");
  const files = readdirSync(dir).filter((f) => f.endsWith(".json"));

  test("there is at least the default world", () => expect(files).toContain("default.json"));

  test.each(files)("%s: only synthetic names and no private text", (f) => {
    const text = readFileSync(join(dir, f), "utf8");
    const w = parseWorld(JSON.parse(text));
    for (const a of w.accounts) expect(a.name, `account ${a.name}`).toMatch(/^(Sim\d{3}|Playback\d{3}|LIVE-TEST|[A-Z]+-TEST)$/);
    // Indicator names come from an allow-list (a deny-list of vendors would have to name them here).
    for (const c of w.charts) for (const i of c.indicators ?? []) expect(i.name, `indicator ${i.name}`).toMatch(/^(Sample[A-Z][A-Za-z0-9]*|EMA|SMA|VOL)$/);
    for (const i of w.instruments) expect(i.fullName, `instrument ${i.fullName}`).toMatch(/^[A-Z]{2,4} \d{2}-\d{2}$/);
    for (const o of w.orders) expect(o.name, `order name ${o.name}`).toMatch(/^[A-Za-z0-9:_ -]{1,40}$/);
    for (const c of w.accounts) expect(c.connection, `connection ${c.connection}`).toMatch(/^(Simulated Data Feed|Test Broker Feed|Playback Connection)$/);
    expect(text).not.toMatch(/https?:\/\//i);
    expect(text).not.toMatch(/notion/i);
    expect(text).not.toMatch(/[A-Za-z]:\\|\/Users\/|\/home\/|AppData/);
    expect(text).not.toMatch(/@[A-Za-z0-9.-]+\.[a-z]{2,}/);
    expect(text).not.toMatch(/password|token|secret|apikey/i);
  });
});

describe("the other new vectors are public-safe too", () => {
  test.each(["trade/gate.json", "notices/rules.json"])("%s", (rel) => {
    const text = readFileSync(join(VECTORS, ...rel.split("/")), "utf8");
    expect(text).not.toMatch(/https?:\/\//i);
    expect(text).not.toMatch(/notion/i);
    expect(text).not.toMatch(/[A-Za-z]:\\|\/Users\/|\/home\/|AppData/);
    expect(text).not.toMatch(/@[A-Za-z0-9.-]+\.[a-z]{2,}/);
  });
});

describe("a fake bridge with a world", () => {
  let f: Awaited<ReturnType<typeof openFake>>;
  afterEach(async () => f && (await f.close()));

  test("the reads come from the world: both account kinds, the position, the foreign stop, the risk", async () => {
    f = await openFake(defaultWorld());
    const acc = (await f.get("/v1/accounts")).data.accounts;
    expect(acc.map((a: any) => [a.name, a.kind])).toEqual([
      ["Sim101", "sim"],
      ["LIVE-TEST", "live"],
    ]);
    const pos = (await f.get("/v1/positions?account=LIVE-TEST")).data.positions;
    expect(pos).toHaveLength(1);
    expect(pos[0]).toMatchObject({ account: "LIVE-TEST", instrument: INSTRUMENT, side: "long", qty: 2, avgPrice: 20000 });
    const orders = (await f.get("/v1/orders?account=Sim101")).data.orders;
    expect(orders).toHaveLength(1);
    expect(orders[0]).toMatchObject({ name: "ForeignStop", type: "StopMarket", stopPrice: 19950, state: "Working", origin: "unknown" });
    const risk = (await f.get("/v1/risk?account=Sim101")).data.risk[0];
    expect(risk).toMatchObject({ qty: 2, protectedQty: 2, unprotectedQty: 0, riskToStops: 200 });
    expect((await f.get("/v1/instruments/MNQ%2012-26")).data).toMatchObject({ tickSize: 0.25, pointValue: 2, lastPrice: 20000 });
  });

  test("charts, indicators and plot values come from the world", async () => {
    f = await openFake(defaultWorld());
    const charts = (await f.get("/v1/charts")).data.charts;
    expect(charts.map((c: any) => [c.chartId, c.periodText, c.helper])).toEqual([
      ["c1", "30 Second", "ready"],
      ["c2", "1 Minute", "ready"],
    ]);
    const chart = (await f.get("/v1/charts/c1")).data;
    expect(chart.indicators.map((i: any) => [i.indicatorId, i.name, i.plots])).toEqual([
      ["i0", "SampleBand", ["Upper", "Lower"]],
      ["i1", "EMA", ["EMA"]],
    ]);
    const values = (await f.get("/v1/charts/c1/indicators/values")).data;
    expect(values.indicators[0].plots.map((p: any) => [p.name, p.values])).toEqual([
      ["Upper", [20010]],
      ["Lower", [19990]],
    ]);
    const bars = (await f.get("/v1/charts/c1/bars?count=5")).data;
    expect(bars.bars).toHaveLength(5);
    expect(bars.bars[0]).toHaveLength(6);
    expect(bars.lastIsForming).toBe(false);
  });

  test("status in a world: switches, the ceiling, allowLive as a deprecated constant true, the daily-loss guard per account", async () => {
    f = await openFake(defaultWorld());
    const s = (await f.get("/v1/status")).data;
    expect(s.switches).toEqual({ agent: true, plans: true, orders: "sim", manage: "sim" });
    expect(s.config).toEqual({ maxQtyCeiling: 10, allowLive: true });
    expect(s.dailyLoss).toHaveLength(1);
    expect(s.dailyLoss[0]).toMatchObject({ account: "Sim101", guard: "on" });
    expect(s.dailyLoss[0].status).toMatchObject({ limitUsd: 500, blocked: false });
    f.bridge.tradeSettings.set("Sim101", { guard: false });
    const off = (await f.get("/v1/status")).data.dailyLoss[0];
    expect(off.guard).toBe("off");
    expect(off.status.limitUsd).toBe(500); // the limit is kept when the guard is off
  });

  test("a world with no ceiling reports null; a world without switches starts as the existing fake does", async () => {
    const w = flatWorld((x) => {
      x.settings.maxQtyCeiling = null;
      delete x.settings.switches;
    });
    f = await openFake(w);
    const s = (await f.get("/v1/status")).data;
    expect(s.config.maxQtyCeiling).toBeNull();
    expect(s.switches).toEqual({ agent: true, plans: true, orders: "dry", manage: "dry" });
  });

  test("without a world, today's goldens are served unchanged and the trade routes answer 501", async () => {
    f = await openFake(undefined);
    const s = (await f.get("/v1/status")).data;
    expect(s.config).toEqual({ maxQtyCeiling: 1, allowLive: true });
    expect((await f.get("/v1/accounts")).data.accounts.map((a: any) => a.name)).toEqual(["Sim101"]);
    const r = await f.post("/v1/trade/enter", {});
    expect(r.status).toBe(501);
    expect(r.error.code).toBe("UNSUPPORTED");
    // notices work without a world (they touch nothing)
    expect((await f.post("/v1/notices", { text: "Level held." })).data.shown).toBe(true);
  });

  test("the world's clock is used and does not advance", async () => {
    f = await openFake(defaultWorld());
    const t1 = (await f.get("/v1/instruments/MNQ%2012-26")).data.lastPriceTime;
    await new Promise((r) => setTimeout(r, 30));
    const t2 = (await f.get("/v1/instruments/MNQ%2012-26")).data.lastPriceTime;
    expect(t1).toBe(t2);
    expect(t1).toBe("2026-01-05T09:30:00.000-05:00");
  });
});
