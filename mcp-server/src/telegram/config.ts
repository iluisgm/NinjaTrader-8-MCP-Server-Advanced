import { mkdirSync, openSync, closeSync, fsyncSync, writeFileSync, readFileSync, renameSync, unlinkSync } from "node:fs";
import { dirname, join } from "node:path";
import { randomUUID } from "node:crypto";
import { z } from "zod";
import { privateDirectory } from "./bridge-port.js";

export const FILL_MODES = ["plan", "all", "off"] as const;
export const PLAN_STATES = ["draft", "armed", "held", "triggered", "filled", "completed", "cancelled", "expired", "disarmed", "failed"] as const;
const id = z.number().int().refine(Number.isSafeInteger, "ID must be a safe integer");
const configSchema = z.strictObject({
  version: z.literal(1), mode: z.enum(["private", "group", "topic"]),
  destination: z.strictObject({ chatId: id.refine((n) => n !== 0), threadId: id.positive().nullable().default(null) }),
  allowedUserIds: z.array(id.positive()).min(1),
  botToken: z.string().min(1).max(512).optional(),
  audience: z.strictObject({ groupDetail: z.enum(["full", "basic"]).default("full"), showAccount: z.boolean().default(false) }).prefault({}),
  notify: z.strictObject({ alerts: z.boolean().default(true), planStates: z.array(z.enum(PLAN_STATES)).default(["triggered", "filled", "held", "cancelled", "expired", "disarmed", "failed"]), fills: z.enum(FILL_MODES).default("plan"), connection: z.boolean().default(true), agentSwitch: z.boolean().default(true) }).prefault({}),
  screenshot: z.strictObject({ onFill: z.boolean().default(true), inGroup: z.boolean().default(true), delayMs: z.number().int().min(0).max(30000).default(1500), preferPeriods: z.array(z.string().min(1).max(50)).min(1).default(["30 Second", "1 Minute"]), minGapSec: z.number().int().min(1).max(3600).default(10) }).prefault({}),
  heartbeatHours: z.number().min(0).max(168).refine((n) => n === 0 || n >= 1, "Heartbeat must be off or at least one hour").default(0),
  commands: z.strictObject({ enabled: z.boolean().default(true), confirmTtlSec: z.number().int().min(5).max(120).default(30), maxAgeSec: z.number().int().min(1).max(3600).default(120) }).prefault({}),
  ai: z.strictObject({ enabled: z.boolean().default(false), provider: z.literal("claude-subscription").default("claude-subscription"),
    access: z.literal("read-only").default("read-only"), model: z.string().regex(/^[a-zA-Z0-9_.:-]{1,100}$/).nullable().default(null),
    dailyTokenCap: z.number().int().min(1000).max(1000000000).default(10000000), monthlyCostCapUsd: z.number().positive().max(100000).default(100),
    usageGuard: z.enum(["on", "off"]).default("off"),
    /** "model": phone photos and chart screenshots are shown to the model. "telegram-only": chart pictures go to Telegram only; phone photos are refused. */
    vision: z.enum(["model", "telegram-only"]).default("model"),
    /** "confirm": the AI may propose trades; each needs the owner's tap on a host-written confirm button. Turned on only from the PC (config-set + acknowledged); the phone can only turn it off. */
    trade: z.enum(["off", "confirm"]).default("off"),
    /** true: the chat may also change charts (period, template, indicators), draw/update/delete drawings, create alerts, draft or discard plans and propose settings. None of these places an order. */
    control: z.boolean().default(true),
    /** Claude effort for every call (the CLI's --effort). null: the CLI default. Switchable from the phone with /effort. */
    effort: z.enum(["low", "medium", "high", "xhigh", "max"]).nullable().default(null),
    maxCallUsd: z.number().min(0.01).max(100).default(25), maxOutputTokens: z.number().int().min(128).max(128000).nullable().default(null),
    systemPromptFile: z.string().min(1).nullable().default(null),
  }).prefault({}),
}).superRefine((c, ctx) => {
  if (c.mode === "private" && (c.destination.chatId < 0 || c.destination.threadId !== null)) ctx.addIssue({ code: "custom", message: "Private mode needs a positive chat ID and no thread." });
  if (c.mode !== "private" && c.destination.chatId > 0) ctx.addIssue({ code: "custom", message: "Group/topic mode needs a negative chat ID." });
  if (c.ai.trade !== "off" && c.mode !== "private") ctx.addIssue({ code: "custom", message: "Phone trading needs private mode." });
  if ((c.mode === "topic") !== (c.destination.threadId !== null)) ctx.addIssue({ code: "custom", message: "Only topic mode has a positive thread ID; use group mode for General without an ID." });
});

export type TelegramConfig = z.infer<typeof configSchema>;
export function parseConfig(raw: unknown): TelegramConfig {
  if (raw && typeof raw === "object" && "routes" in raw) throw new Error("Per-category destinations are not supported yet.");
  const parsed = configSchema.safeParse(raw);
  if (!parsed.success) throw new Error(`Invalid Telegram config: ${parsed.error.issues.map((e) => `${e.path.join(".") || "config"}: ${e.message}`).join("; ")}`);
  return parsed.data;
}
export function loadConfig(directory = privateDirectory()): TelegramConfig { return parseConfig(JSON.parse(readFileSync(join(directory, "telegram.json"), "utf8"))); }
export function tokenFor(config: TelegramConfig, env = process.env): string {
  const token = env.NT8_TELEGRAM_TOKEN?.trim() || config.botToken;
  if (!token) throw new Error("Set NT8_TELEGRAM_TOKEN or run setup to save a bot token.");
  return token;
}
export function atomicWrite(path: string, value: unknown): void {
  mkdirSync(dirname(path), { recursive: true });
  const temp = `${path}.${randomUUID()}.tmp`;
  let fd: number | undefined;
  try {
    fd = openSync(temp, "wx", 0o600); writeFileSync(fd, JSON.stringify(value, null, 2) + "\n", "utf8"); fsyncSync(fd); closeSync(fd); fd = undefined;
    renameSync(temp, path);
  } finally {
    if (fd !== undefined) closeSync(fd);
    try { unlinkSync(temp); } catch (e: any) { if (e.code !== "ENOENT") throw e; }
  }
}
export function saveConfig(directory: string, config: TelegramConfig): void { atomicWrite(join(directory, "telegram.json"), parseConfig(config)); }
