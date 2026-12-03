import type { TelegramConfig } from "./config.js";
import { textField } from "./format.js";
import type { BridgePort, Row } from "./types.js";

export interface ScreenshotPort extends Pick<BridgePort, "plan" | "identity"> {
  charts(): Promise<{ charts: Row[] }>;
  screenshot(chartId: string): Promise<Row>;
}
export interface Png { bytes: Uint8Array; width: number; height: number; documentOnly: boolean }
export const MAX_PNG_BYTES = 4 * 1024 * 1024;
export function decodeScreenshot(raw: Row, chartId: string): Png {
  const { width, height, base64 } = raw;
  if (raw.chartId !== chartId || raw.mime !== "image/png" || !Number.isSafeInteger(width) || !Number.isSafeInteger(height)
    || Number(width) < 1 || Number(height) < 1 || Number(width) * Number(height) > 40000000
    || typeof base64 !== "string" || base64.length > Math.ceil(MAX_PNG_BYTES / 3) * 4
    || base64.length % 4 !== 0 || !/^[A-Za-z0-9+/]*={0,2}$/.test(base64)) throw new Error("INVALID_SCREENSHOT");
  const bytes = Buffer.from(base64, "base64");
  if (bytes.length < 33 || bytes.length > MAX_PNG_BYTES || bytes.toString("base64") !== base64
    || !bytes.subarray(0, 8).equals(Buffer.from([137, 80, 78, 71, 13, 10, 26, 10]))
    || bytes.readUInt32BE(8) !== 13 || bytes.toString("ascii", 12, 16) !== "IHDR"
    || bytes.readUInt32BE(16) !== width || bytes.readUInt32BE(20) !== height) throw new Error("INVALID_SCREENSHOT");
  const w = Number(width), h = Number(height);
  return { bytes, width: w, height: h, documentOnly: w + h > 10000 || Math.max(w / h, h / w) > 20 };
}
const periodKey = (p: unknown): string => {
  if (!p || typeof p !== "object") return "";
  const row = p as Row;
  return typeof row.type === "string" && Number.isSafeInteger(row.value) ? `${row.value} ${row.type}` : "";
};
export async function fillCharts(port: ScreenshotPort, instrument: string, preferences: string[], origin: string): Promise<Row[]> {
  let plan: Row | undefined;
  if (/^plan:p_[0-9]+$/.test(origin)) {
    try { plan = (await port.plan(origin.slice(5))).plan; } catch { /* Old/deleted plans fall back to configured periods. */ }
  }
  const { charts } = await port.charts();
  const host = plan?.hostChart && typeof plan.hostChart === "object" ? plan.hostChart as Row : undefined;
  if (host && host.instrument !== instrument) return [];
  const expected = periodKey(host?.period);
  const ranked = charts.filter((c) => c.instrument === instrument && (!expected || periodKey(c.period) === expected))
    .map((c, index) => ({ c, index, rank: expected ? 0 : preferences.indexOf(periodKey(c.period) || textField(c.periodText)) }))
    .filter((x) => expected || x.rank >= 0)
    .sort((a, b) => Number(b.c.chartId === plan?.hostChartId) - Number(a.c.chartId === plan?.hostChartId)
      || a.rank - b.rank || Number(b.c.helper === "ready") - Number(a.c.helper === "ready") || a.index - b.index);
  return ranked.slice(0, 3).map((x) => x.c);
}
export function picturesAllowed(config: TelegramConfig): boolean { return config.mode === "private" || config.screenshot.inGroup; }
