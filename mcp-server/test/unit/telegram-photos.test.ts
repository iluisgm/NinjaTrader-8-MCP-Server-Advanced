import { readFileSync } from "node:fs";
import { afterEach, expect, test, vi } from "vitest";
import { BotApi, BotApiError } from "../../src/telegram/botapi.js";
import { parseConfig } from "../../src/telegram/config.js";
import { Privacy } from "../../src/telegram/format.js";
import { Photos, type FillPicture } from "../../src/telegram/photos.js";
import { decodeScreenshot, fillCharts } from "../../src/telegram/screenshots.js";
import { Sender } from "../../src/telegram/sender.js";
import { FakeTelegram, TEST_BOT_TOKEN } from "../helpers/fake-telegram.js";

const png = JSON.parse(readFileSync(new URL("../../../shared/vectors/wire/screenshot.json", import.meta.url), "utf8"));
const cfg = (patch: any = {}) => parseConfig({ version: 1, mode: "private", destination: { chatId: 42 }, allowedUserIds: [42], screenshot: { delayMs: 0 }, ...patch });
const chart = (id: string, value = 1, helper = "ready") => ({ chartId: id, instrument: "TEST", period: { type: "Minute", value }, helper });
const identity = { pid: 1, startedAt: "fixture" };
const job = (patch: Partial<FillPicture> = {}): FillPicture => ({ event: { seq: 1, time: new Date().toISOString(), type: "execution", data: { instrument: "TEST", origin: "plan:p_0001" } }, text: "FILL TEST", first: Date.now(), delivered: Promise.resolve(true), session: JSON.stringify(identity), ...patch });
let bot: FakeTelegram | undefined;
afterEach(async () => { await bot?.close(); bot = undefined; vi.useRealTimers(); });

test("validates the PNG envelope, exact chart, decoded dimensions, base64 and byte ceiling", () => {
  expect(decodeScreenshot(png, "c1").bytes.byteLength).toBeGreaterThan(33);
  for (const patch of [{ chartId: "other" }, { mime: "image/jpeg" }, { width: 2 }, { height: -1 }, { base64: "oops" }, { base64: png.base64 + "\n" }, { base64: "A".repeat(6000000) }])
    expect(() => decodeScreenshot({ ...png, ...patch }, "c1")).toThrow("INVALID_SCREENSHOT");
  const wrong = Buffer.from(png.base64, "base64"); wrong[0] = 0;
  expect(() => decodeScreenshot({ ...png, base64: wrong.toString("base64") }, "c1")).toThrow();
});

test("matches plan chart and stored instrument/period, falls back across at most three current charts", async () => {
  const port: any = { plan: async () => ({ plan: { hostChartId: "chosen", hostChart: { instrument: "TEST", period: { type: "Minute", value: 5 } } } }), charts: async () => ({ charts: [chart("wrong", 1), chart("missing", 5, "missing"), chart("chosen", 5), chart("ready", 5), chart("fourth", 5)] }) };
  expect((await fillCharts(port, "TEST", ["1 Minute"], "plan:p_0001")).map((c) => c.chartId)).toEqual(["chosen", "ready", "fourth"]);
  expect(await fillCharts(port, "OTHER", ["1 Minute"], "plan:p_0001")).toEqual([]);
  expect((await fillCharts(port, "TEST", ["1 Minute"], "unknown")).map((c) => c.chartId)).toEqual(["wrong"]);
});

test("a picture waits for fill text delivery, then uploads multipart to the configured topic", async () => {
  bot = await new FakeTelegram().start(); let now = Date.now();
  const c = cfg({ mode: "topic", destination: { chatId: -42, threadId: 7 } });
  const sender = new Sender(new BotApi(TEST_BOT_TOKEN, { baseUrl: bot.baseUrl, attempts: 1 }), c.destination, true, { now: () => now, sleep: async (ms) => { now += ms; } });
  const port: any = { identity: () => identity, plan: async () => ({ plan: { hostChartId: "c1" } }), charts: async () => ({ charts: [chart("c1")] }), screenshot: async () => png };
  const photos = new Photos(c, port, sender, new Privacy(c), { now: () => now });
  photos.fill(job({ first: now, delivered: sender.send("FILL TEST") }));
  await photos.flush(); await sender.flush();
  expect(bot.calls.map((c) => c.method)).toEqual(["sendMessage", "sendPhoto"]);
  expect(bot.calls[1].body).toContain('name="photo"; filename="chart.png"');
  expect(bot.calls[1].body).toContain('name="message_thread_id"\r\n\r\n7');
  expect(bot.calls[1].body).toContain("captured"); expect(bot.calls[1].body).toContain("after fill receipt");
  await photos.close(); await sender.close();
});

test("failed photo falls back to a separately paced document; forbidden media leaves text usable", async () => {
  let now = 0; const calls: Array<[string, number]> = [];
  const sender = new Sender({ sendMessage: async () => { calls.push(["text", now]); }, sendPhoto: async () => { calls.push(["photo", now]); throw new BotApiError(400, "sendPhoto"); }, sendDocument: async () => { calls.push(["document", now]); } }, { chatId: 42, threadId: null }, false, { now: () => now, sleep: async (ms) => { now += ms; } });
  expect(await sender.photo(new Uint8Array(1), "caption")).toBe(true);
  await sender.send("after"); expect(calls.map(([method]) => method)).toEqual(["photo", "document", "text"]);
  expect(calls[1][1] - calls[0][1]).toBeGreaterThanOrEqual(1000); await sender.close();
  const failed = vi.fn(); const text = vi.fn(async () => {});
  const forbidden = new Sender({ sendMessage: text, sendPhoto: async () => { throw new BotApiError(403, "sendPhoto"); }, sendDocument: async () => {} }, { chatId: 42, threadId: null }, false, { sleep: async () => {}, now: () => now += 1000 });
  expect(await forbidden.photo(new Uint8Array(1), "caption", false, failed)).toBe(false);
  expect(await forbidden.send("still available")).toBe(true); expect(failed).toHaveBeenCalledTimes(1); expect(text).toHaveBeenCalledOnce(); await forbidden.close();
});

test.each(["CHART_NOT_VISIBLE", "TIMEOUT", "CHART_NOT_FOUND"])("%s retries once then sends only one failure note after text", async (code) => {
  let now = Date.now(); const messages: string[] = [];
  const c = cfg(), sender = new Sender({ sendMessage: async (_d, text) => { messages.push(text); } }, c.destination, false, { now: () => now, sleep: async (ms) => { now += ms; } });
  const screenshot = vi.fn(async () => { throw { code }; });
  const port: any = { identity: () => identity, plan: async () => ({ plan: {} }), charts: async () => ({ charts: [chart("c1")] }), screenshot };
  const photos = new Photos(c, port, sender, new Privacy(c), { now: () => now, sleep: async (ms) => { now += ms; } });
  photos.fill(job({ first: now, delivered: sender.send("FILL TEST") })); await photos.flush(); await sender.flush();
  expect(screenshot).toHaveBeenCalledTimes(2); expect(messages).toHaveLength(2); expect(messages[0]).toBe("FILL TEST"); expect(messages[1]).toContain(code);
  await photos.close(); await sender.close();
});

test("group pictures-off, throttle, stale session and dropped text suppress uploads", async () => {
  const screenshot = vi.fn(async () => png); const port: any = { identity: () => identity, plan: async () => ({ plan: {} }), charts: async () => ({ charts: [chart("c1")] }), screenshot };
  const c = cfg({ mode: "group", destination: { chatId: -42 }, screenshot: { inGroup: false } });
  const sender = new Sender({ sendMessage: async () => {} }, c.destination, true);
  const off = new Photos(c, port, sender, new Privacy(c)); off.fill(job()); await off.flush(); expect(screenshot).not.toHaveBeenCalled(); await off.close();
  const on = cfg(), photos = new Photos(on, port, sender, new Privacy(on));
  photos.fill(job({ delivered: Promise.resolve(false) })); photos.fill(job()); await photos.flush(); expect(screenshot).toHaveBeenCalledTimes(1);
  const restarted = new Photos(on, port, sender, new Privacy(on)); restarted.fill(job({ session: "different" })); await restarted.flush(); expect(screenshot).toHaveBeenCalledTimes(1);
  await photos.close(); await restarted.close(); await sender.close();
});

test("queued image storage stays under 20 MB and pending text receipts settle on close", async () => {
  const sender = new Sender({ sendMessage: async () => {}, sendPhoto: async () => {}, sendDocument: async () => {} }, { chatId: 42, threadId: null }, false, { sleep: (_ms, signal) => new Promise((_r, reject) => signal?.addEventListener("abort", () => reject(new Error("stopped")), { once: true })) });
  const receipts: Promise<boolean>[] = [];
  for (let n = 0; n < 30; n++) receipts.push(sender.photo(new Uint8Array(4 * 1024 * 1024), "caption"));
  expect(sender.imageBytes).toBeLessThanOrEqual(20 * 1024 * 1024);
  receipts.push(sender.send("pending")); await sender.close(20); await Promise.all(receipts);
});
