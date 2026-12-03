import { readFileSync } from "node:fs";
import { join } from "node:path";
import { z } from "zod";
import { atomicWrite, FILL_MODES } from "./config.js";

const schema = z.strictObject({
  updateOffset: z.number().int().nonnegative().refine(Number.isSafeInteger).default(0),
  muteUntil: z.number().nonnegative().default(0),
  eventsCursor: z.number().int().nonnegative().refine(Number.isSafeInteger).default(0),
  bridgeSession: z.strictObject({ pid: z.number().int().positive(), startedAt: z.string().min(1) }).nullable().default(null),
  fillsOverride: z.enum(FILL_MODES).nullable().default(null),
});
export type TelegramState = z.infer<typeof schema>;
export class StateStore {
  value: TelegramState;
  private readonly path: string;
  constructor(directory: string) {
    this.path = join(directory, "telegram-state.json");
    let raw: unknown = {};
    try { raw = JSON.parse(readFileSync(this.path, "utf8")); } catch (e: any) { if (e.code !== "ENOENT") throw new Error("Telegram state is unreadable; repair it before starting."); }
    const result = schema.safeParse(raw);
    if (!result.success) throw new Error("Telegram state is invalid; repair it before starting.");
    this.value = result.data;
  }
  save(patch: Partial<TelegramState> = {}): void {
    const next = schema.parse({ ...this.value, ...patch });
    atomicWrite(this.path, next); this.value = next;
  }
}
