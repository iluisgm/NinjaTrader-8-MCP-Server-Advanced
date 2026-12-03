import { setTimeout } from "node:timers/promises";

export type Sleep = (ms: number, signal?: AbortSignal) => Promise<void>;
export const sleep: Sleep = async (ms, signal) => { await setTimeout(ms, undefined, { signal }); };
export const errorCode = (e: unknown): string => typeof e === "object" && e !== null && "code" in e ? String(e.code) : "UNEXPECTED_ERROR";
