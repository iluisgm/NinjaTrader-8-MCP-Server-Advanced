import { parseConfig, type TelegramConfig } from "./config.js";

/** Both setup surfaces use the same merge/defaults and always reset AI after enrollment. */
export function buildConfig(previous: TelegramConfig | undefined, input: {
  mode: TelegramConfig["mode"]; destination: TelegramConfig["destination"]; allowedUserIds: number[];
  botToken?: string; audience?: Partial<TelegramConfig["audience"]>;
  notify?: Partial<TelegramConfig["notify"]>; screenshot?: Partial<TelegramConfig["screenshot"]>;
  heartbeatHours?: number; commands?: Partial<TelegramConfig["commands"]>;
}): TelegramConfig {
  return parseConfig({ ...(previous ?? {}), version: 1, mode: input.mode, destination: input.destination,
    allowedUserIds: [...new Set(input.allowedUserIds)], botToken: input.botToken,
    audience: { ...previous?.audience, ...input.audience }, notify: { ...previous?.notify, ...input.notify },
    screenshot: { ...previous?.screenshot, ...input.screenshot },
    heartbeatHours: input.heartbeatHours ?? previous?.heartbeatHours,
    commands: { ...previous?.commands, ...input.commands }, ai: { ...previous?.ai, enabled: false, trade: "off" } });
}
