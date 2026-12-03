import { readFileSync } from "node:fs";
import { join } from "node:path";
import { afterEach, expect, test, vi } from "vitest";
import { BotApi } from "../../src/telegram/botapi.js";
import { ClaudeSubscription, claudeArgs, encodeStreamPrompt, streamEnvelope } from "../../src/telegram/ai/claude.js";
import { IMAGE_LIMITS, messageImage, pickPhoto, sniffImage } from "../../src/telegram/ai/images.js";
import { fakeClaude } from "../helpers/fake-claude.js";
import { FakeTelegram, TEST_BOT_TOKEN } from "../helpers/fake-telegram.js";
import { aiHarness, envelope, message } from "../helpers/telegram-ai-harness.js";

const cleanups: Array<() => Promise<void>> = [];
let fake: FakeTelegram | undefined;
afterEach(async () => { for (const close of cleanups.splice(0)) await close(); await fake?.close(); fake = undefined; vi.useRealTimers(); });

/** Minimal PNG header: signature + IHDR(width,height) — enough for the host's checks. */
const png = (width = 4, height = 3) => { const b = Buffer.alloc(33); Buffer.from([137, 80, 78, 71, 13, 10, 26, 10]).copy(b); b.writeUInt32BE(13, 8); b.write("IHDR", 12, "ascii"); b.writeUInt32BE(width, 16); b.writeUInt32BE(height, 20); return b; };
const jpeg = () => Buffer.from([0xff, 0xd8, 0xff, 0xe0, 0, 0, 0, 0, 0, 0]);
const photo = (fileId: string, fields: any = {}) => ({ ...message("", Date.now()).message, text: undefined, photo: [{ file_id: fileId + "-small", width: 90, height: 90, file_size: 1000 }, { file_id: fileId, width: 1280, height: 960, file_size: 90000 }], ...fields });
const ctx = (m: any) => ({ userId: 42, message: m });
function create(files: Record<string, Buffer | Error> = {}, options: Parameters<typeof aiHarness>[0] = {}) {
  const download = vi.fn(async (fileId: string) => { const f = files[fileId]; if (!f || f instanceof Error) throw new Error("IMAGE_UNAVAILABLE"); return f; });
  const h = aiHarness({ ...options, feedback: { images: { download }, ...options.feedback } }); cleanups.push(h.close);
  const sent = () => (h.model.chat as any).mock.calls.map((c: any[]) => c[4]);
  return { ...h, download, sent };
}

test("image format comes from the bytes: png, jpeg, gif, webp; anything else is refused", () => {
  expect(sniffImage(png())).toBe("image/png"); expect(sniffImage(jpeg())).toBe("image/jpeg");
  expect(sniffImage(Buffer.from("GIF89a....."))).toBe("image/gif");
  expect(sniffImage(Buffer.concat([Buffer.from("RIFF"), Buffer.alloc(4), Buffer.from("WEBPVP8 ")]))).toBe("image/webp");
  expect(sniffImage(Buffer.from("ftypheic and friends"))).toBeUndefined(); expect(sniffImage(Buffer.from("<svg/>"))).toBeUndefined(); expect(sniffImage(Buffer.alloc(0))).toBeUndefined();
});
test("a photo uses the largest size that fits; documents must be real image types under the limit", () => {
  expect(pickPhoto([{ file_id: "a", width: 90, height: 90 }, { file_id: "b", width: 1280, height: 960, file_size: 400000 }, { file_id: "c", width: 2560, height: 1920, file_size: IMAGE_LIMITS.bytes + 1 }])).toMatchObject({ fileId: "b" });
  expect(pickPhoto([{ file_id: "c", width: 2560, height: 1920, file_size: IMAGE_LIMITS.bytes + 1 }])).toBeUndefined();
  const base = message("x").message;
  expect(messageImage({ ...base, document: { file_id: "d", mime_type: "image/heic" } })).toEqual({ refused: "UNSUPPORTED" });
  expect(messageImage({ ...base, document: { file_id: "d", mime_type: "image/png", file_size: IMAGE_LIMITS.bytes + 1 } })).toEqual({ refused: "TOO_LARGE" });
  expect(messageImage({ ...base, document: { file_id: "d", mime_type: "application/pdf" } })).toBeUndefined();
  expect(messageImage({ ...base, document: { file_id: "d", mime_type: "image/webp", file_size: 10 } })).toMatchObject({ ref: { fileId: "d" } });
});

test("a photo with a caption becomes one turn; the caption is the question and the image reaches the model", async () => {
  const h = create({ p1: png() });
  await h.ai.message(ctx(photo("p1", { caption: "what pattern is this?" })));
  expect(h.download).toHaveBeenCalledWith("p1", IMAGE_LIMITS.bytes, expect.anything());
  const images = h.sent()[0]; expect(images).toHaveLength(1); expect(images[0]).toMatchObject({ mime: "image/png" }); expect(images[0].label).toContain("phone photo");
  expect((h.model.chat as any).mock.calls[0][1].at(-1)).toEqual({ role: "user", text: "what pattern is this?" });
  expect(h.messages).toEqual(["done"]);
});
test("a captionless photo waits for a question (10 minutes) and then rides along with it", async () => {
  let now = Date.now(); const h = create({ p1: png() }, { now: () => now });
  await h.ai.message(ctx(photo("p1", { date: now / 1000 })));
  expect(h.model.chat).not.toHaveBeenCalled(); expect(h.messages.at(-1)).toContain("Image received");
  now += 30000; await h.ai.message(ctx({ ...message("describe it", now).message }));
  expect(h.sent()[0]).toHaveLength(1);
});
test("an expired captionless photo is not attached to a later question", async () => {
  let now = Date.now(); const h = create({ p1: png() }, { now: () => now });
  await h.ai.message(ctx(photo("p1", { date: now / 1000 })));
  now += IMAGE_LIMITS.pendingMs + 1000; await h.ai.message(ctx({ ...message("hello", now).message }));
  expect(h.sent()[0]).toEqual([]);
});
test("an album with one caption becomes a single turn with every image, after a short settle window", async () => {
  vi.useFakeTimers(); const h = create({ a: png(), b: jpeg(), c: png(5, 5) });
  await h.ai.message(ctx(photo("a", { media_group_id: "g1", caption: "compare these" })));
  await h.ai.message(ctx(photo("b", { media_group_id: "g1" }))); await h.ai.message(ctx(photo("c", { media_group_id: "g1" })));
  expect(h.model.chat).not.toHaveBeenCalled();
  await vi.advanceTimersByTimeAsync(IMAGE_LIMITS.albumSettleMs + 100);
  expect(h.model.chat).toHaveBeenCalledTimes(1); expect(h.sent()[0].map((i: any) => i.mime)).toEqual(["image/png", "image/jpeg", "image/png"]);
});
test("a captionless album is held for the next question", async () => {
  vi.useFakeTimers(); const h = create({ a: png(), b: png() });
  await h.ai.message(ctx(photo("a", { media_group_id: "g2" }))); await h.ai.message(ctx(photo("b", { media_group_id: "g2" })));
  await vi.advanceTimersByTimeAsync(IMAGE_LIMITS.albumSettleMs + 100);
  expect(h.model.chat).not.toHaveBeenCalled(); expect(h.messages.at(-1)).toContain("2 images received");
  await h.ai.message(ctx({ ...message("compare").message })); expect(h.sent()[0]).toHaveLength(2);
});
test("the last images stay in memory for follow-ups, in RAM only, and /ai reset clears them", async () => {
  let now = Date.now(); const h = create({ p1: png() }, { now: () => now });
  await h.ai.message(ctx(photo("p1", { caption: "first", date: now / 1000 })));
  now += 60001; await h.ai.message(ctx({ ...message("and the second one?", now).message }));
  expect(h.sent()[1]).toHaveLength(1);
  await h.ai.command(["reset"]); now += 60001; await h.ai.message(ctx({ ...message("again", now).message })); expect(h.sent()[2]).toEqual([]);
});
test("retention keeps at most the last six images", async () => {
  let now = Date.now(); const files: Record<string, Buffer> = {}; for (let n = 0; n < 9; n++) files["p" + n] = png(n + 1, 1);
  const h = create(files, { now: () => now });
  for (let n = 0; n < 9; n++) { now += 60001; await h.ai.message(ctx(photo("p" + n, { caption: "look " + n, date: now / 1000 }))); }
  now += 60001; await h.ai.message(ctx({ ...message("last", now).message })); expect(h.sent().at(-1)).toHaveLength(IMAGE_LIMITS.retained);
});
test("too large, HEIC, non-image bytes and failed downloads are refused with no model call", async () => {
  const h = create({ ok: Buffer.from("not an image at all, just text"), gone: new Error("x") });
  const big = photo("big", { photo: [{ file_id: "big", width: 4000, height: 3000, file_size: IMAGE_LIMITS.bytes + 1 }] });
  await h.ai.message(ctx(big)); expect(h.messages.at(-1)).toContain("Image refused"); expect(h.download).not.toHaveBeenCalled();
  await h.ai.message(ctx({ ...message("x").message, text: undefined, document: { file_id: "h", mime_type: "image/heic" } })); expect(h.messages.at(-1)).toContain("Image refused");
  await h.ai.message(ctx(photo("ok", { caption: "q" }))); expect(h.messages.at(-1)).toContain("could not be downloaded");
  await h.ai.message(ctx(photo("gone", { caption: "q" }))); expect(h.messages.at(-1)).toContain("could not be downloaded");
  expect(h.model.chat).not.toHaveBeenCalled(); for (const m of h.messages) expect(m).toContain("Nothing was executed");
});
test("vision telegram-only refuses phone photos and sends no image to the model", async () => {
  const h = create({ p1: png() }, { ai: { vision: "telegram-only" } });
  await h.ai.message(ctx(photo("p1", { caption: "q" }))); expect(h.messages.at(-1)).toContain("telegram-only"); expect(h.model.chat).not.toHaveBeenCalled();
  await h.ai.message(ctx({ ...message("text only").message })); expect(h.sent()[0]).toEqual([]);
});
test("a chart screenshot is queued to Telegram and shown to the model in the next round", async () => {
  const h = create(); const shot = png(800, 600);
  h.observer.call.mockImplementation(async () => ({ content: [{ type: "text", text: "{}" }, { type: "image", mimeType: "image/png", data: shot.toString("base64") }] }));
  let calls = 0; (h.model.chat as any).mockImplementation(async () => ({ output: calls++ === 0 ? { text: "", toolCalls: [{ name: "screenshot_chart", arguments: { chartId: "c1" } }] } : { text: "I see it", toolCalls: [] }, usage: { tokens: 1, costUsd: 0 } }));
  await h.ai.message(ctx({ ...message("screenshot my chart and describe it").message }));
  expect(h.sent()[0]).toEqual([]); expect(h.sent()[1]).toHaveLength(1); expect(h.sent()[1][0].label).toContain("chart screenshot c1");
  expect(h.messages).toEqual(["I see it"]);
});
test("stream args differ from the text path only in the format flags; every isolation flag stays", () => {
  const h = create(), text = claudeArgs("system", h.config.ai), stream = claudeArgs("system", h.config.ai, true);
  const strip = (a: string[]) => { const copy = [...a]; for (const flag of ["--input-format", "--output-format"]) { const i = copy.indexOf(flag); if (i >= 0) copy.splice(i, 2); } return copy.filter((x) => x !== "--verbose"); };
  expect(strip(stream)).toEqual(strip(text));
  expect(stream).toEqual(expect.arrayContaining(["--tools", "", "--safe-mode", "--restricted", "--strict-mcp-config", "--max-turns", "3", "--input-format", "stream-json", "--output-format", "stream-json", "--verbose"]));
  expect(text).not.toContain("--input-format");
});
test("the stream prompt is one user line: image blocks first, then the same JSON prompt", () => {
  const line = encodeStreamPrompt([{ role: "user", text: "q" }], [], [{ mime: "image/png", data: "QUJD", label: "chart screenshot c1" }]);
  expect(line.endsWith("\n")).toBe(true); const m = JSON.parse(line);
  expect(m.type).toBe("user"); expect(m.message.content[0]).toEqual({ type: "image", source: { type: "base64", media_type: "image/png", data: "QUJD" } });
  expect(m.message.content[1].text).toContain("#1 chart screenshot c1"); expect(m.message.content[1].text).toContain('"turns"');
  expect(streamEnvelope('{"type":"system"}\nnot json\n{"type":"result","a":1}\n{"type":"result","a":2}\n')).toEqual({ type: "result", a: 2 }); expect(streamEnvelope('{"type":"system"}\n')).toBeUndefined();
});
test("a real child receives image blocks over stream-json and its result line is parsed", async () => {
  const h = create(), capture = join(h.dir, "input.json");
  const model = new ClaudeSubscription(h.dir, h.config.ai, fakeClaude(h.dir, { capture, result: envelope("saw it") }));
  const reply = await model.chat("system", [{ role: "user", text: "look" }], [], new AbortController().signal, [{ mime: "image/jpeg", data: "QUJD", label: "phone photo" }]);
  expect(reply.output.text).toBe("saw it");
  const seen = JSON.parse(readFileSync(capture, "utf8")); expect(seen.args).toEqual(expect.arrayContaining(["--input-format", "stream-json", "--verbose"]));
  expect(JSON.parse(seen.input).message.content[0].source.media_type).toBe("image/jpeg");
  // No images: the plain text path, untouched.
  const plain = join(h.dir, "plain.json"), text = new ClaudeSubscription(h.dir, h.config.ai, fakeClaude(h.dir, { capture: plain }));
  await text.chat("system", [{ role: "user", text: "hi" }], [], new AbortController().signal); expect(JSON.parse(readFileSync(plain, "utf8")).args).not.toContain("--input-format");
});

test("the Bot API downloads photos through getFile; the token never appears in errors; paths and sizes are checked", async () => {
  fake = await new FakeTelegram().start(); const bot = new BotApi(TEST_BOT_TOKEN, { baseUrl: fake.baseUrl, sleep: async () => {} });
  fake.files.set("photos/file_1.jpg", jpeg());
  const info = await bot.getFile("photos/file_1.jpg"); expect(info.file_path).toBe("photos/file_1.jpg");
  expect(Buffer.from(await bot.downloadFile(info.file_path!, 1000))).toEqual(jpeg());
  for (const path of ["../etc/passwd", "photos/../x", "a b", "", "x".repeat(300), "https://evil.example/x"]) await expect(bot.downloadFile(path, 1000)).rejects.toThrow("downloadFile");
  fake.files.set("big.bin", Buffer.alloc(2000)); await expect(bot.downloadFile("big.bin", 1000)).rejects.toMatchObject({ code: 413 });
  const error = await bot.downloadFile("missing.jpg", 1000).catch((e) => e); expect(String(error.message)).not.toContain(TEST_BOT_TOKEN); expect(error.code).toBe(404);
});
