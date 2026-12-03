import { createRequire } from "node:module";
import { mkdtempSync, readFileSync, rmSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { fileURLToPath, pathToFileURL } from "node:url";
import { afterEach, beforeEach, expect, test } from "vitest";
import { readSession } from "../../src/bridge/session.js";
import { FakeBridge } from "../../src/fake/server.js";
import { Controller } from "../../src/telegram/ai/control.js";

/** The real standard-profile control child against the owned in-process fake bridge only. */
if (process.env.CONTRACT_USE_FAKE !== "1" || process.env.CONTRACT_ALLOW_WRITES !== "1") throw new Error("Control contracts require both fake-only switches (CONTRACT_USE_FAKE=1 CONTRACT_ALLOW_WRITES=1).");
const options = { entrypoint: fileURLToPath(new URL("../../src/index.ts", import.meta.url)), runtimeArgs: ["--import", pathToFileURL(createRequire(import.meta.url).resolve("tsx")).href] };
let fake: FakeBridge, dir: string, old: string | undefined;
beforeEach(async () => {
  old = process.env.NT8BRIDGE_DIR; dir = mkdtempSync(join(tmpdir(), "nt8-phone-control-")); process.env.NT8BRIDGE_DIR = dir;
  const world = JSON.parse(readFileSync(join(import.meta.dirname, "..", "..", "..", "shared", "vectors", "world", "default.json"), "utf8"));
  fake = new FakeBridge({ port: 0, world }); await fake.start();
});
afterEach(async () => { await fake.close(); if (old === undefined) delete process.env.NT8BRIDGE_DIR; else process.env.NT8BRIDGE_DIR = old; rmSync(dir, { recursive: true, force: true }); });

test("the real control child changes a chart period and draws a line, refuses execution tools, and exposes none", async () => {
  if (process.env.NT8BRIDGE_DIR !== dir || readSession().token !== fake.token) throw new Error("refusing an unowned session");
  const c = new Controller(dir, options), signal = new AbortController().signal;
  try {
    const period = await c.call("set_chart_period", { chartId: "c1", period: "60 Minute" }, signal);
    expect(period.isError, JSON.stringify(period.content)).not.toBe(true);
    const line = await c.call("draw_line", { chartId: "c1", kind: "hline", price: 20010, label: "R1", style: { color: "#FF0000", opacity: 9 } }, signal);
    expect(line.isError, JSON.stringify(line.content)).not.toBe(true);
    await expect(c.call("enter_position", {}, signal)).rejects.toThrow("forbidden");
    await expect(c.call("ultra_off", {}, signal)).rejects.toThrow("forbidden");
    await expect(c.call("set_chart_period", { chartId: "c1" }, signal)).rejects.toThrow("invalid");
  } finally { await c.close(); }
}, 90000);
