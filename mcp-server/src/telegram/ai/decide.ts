import type { FrozenAction } from "./actions.js";

/**
 * The one place that decides how a phone action is executed. Today every action needs the owner's tap, and Ultra is never read here.
 * A later phase may add a fresh Ultra read and a "direct" path in exactly this function; nothing else changes.
 */
export type UltraState = { readonly kind: "not-read" };
export const ULTRA_NOT_READ: UltraState = Object.freeze({ kind: "not-read" });
export type ExecutionPath = "confirm";
export function decideExecution(_action: FrozenAction, _ultra: UltraState): ExecutionPath { return "confirm"; }
