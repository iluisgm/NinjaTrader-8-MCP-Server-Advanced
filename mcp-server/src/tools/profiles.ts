import { EXECUTION_TOOL_NAMES, HELPER_TOOL_NAMES } from "../schemas/trade.js";
import { executionTools, helperTools } from "./execution.js";
import { allTools } from "./index.js";
import { observerDraftPlan } from "./plans.js";
import type { ToolDef } from "./registry.js";

/**
 * Tool profiles of the MCP server (DRAFT D-067, spec §5). `NT8_MCP_PROFILE` or `--profile` picks one; the default is `standard`.
 * - `standard`: today's tools and nothing else. No execution tool. This is what every existing client keeps getting.
 * - `trader`: standard plus the nine execution tools plus `get_action_result` and `send_notice`. Opt-in: money tools are never registered by default.
 * - `observer`: a **positive allow-list** (OBSERVER_ALLOWED): reads, drafting (with a `draft_plan` that has no `ultra` field), alerts and the notice tool.
 *   Anything not on the list is excluded by default, so a tool added later stays out of Observation Mode until someone adds it on purpose.
 * An unknown profile name is an error at start; it never falls back to a wider profile.
 */
export type Profile = "standard" | "trader" | "observer";
export const PROFILES: readonly Profile[] = ["standard", "trader", "observer"];

export class ProfileError extends Error {}

export function parseProfile(raw: string | undefined): Profile {
  const name = (raw ?? "").trim();
  if (name === "") return "standard";
  if ((PROFILES as readonly string[]).includes(name)) return name as Profile;
  throw new ProfileError(`Unknown tool profile '${name}'. Use one of: ${PROFILES.join(", ")} (NT8_MCP_PROFILE or --profile). Nothing was started.`);
}

/** Observation Mode's tools, by name (spec §5.2). `draft_plan` is the observer variant. Everything else is excluded. */
export const OBSERVER_ALLOWED: ReadonlySet<string> = new Set([
  // reads
  "bridge_status",
  "list_charts",
  "get_chart",
  "get_bars",
  "get_indicator_values",
  "screenshot_chart",
  "get_instrument",
  "list_accounts",
  "get_positions",
  "get_orders",
  "get_open_risk",
  "get_events",
  "list_drawings",
  "list_chart_templates",
  "list_platform_settings",
  "list_setting_proposals",
  "list_plan_adapters",
  "check_plan",
  "list_plans",
  "get_plan",
  "list_alerts",
  "get_action_result",
  // drafting
  "draft_plan",
  "discard_draft",
  // alerts
  "create_price_alert",
  "create_condition_alert",
  "remove_alert",
  // the silent notice
  "send_notice",
]);

/** The tools a profile registers. */
export function toolsFor(profile: Profile): ToolDef[] {
  const standard = allTools();
  if (profile === "standard") return standard;
  if (profile === "trader") return [...standard, ...executionTools, ...helperTools];
  const pool = [...standard, ...helperTools];
  const out = pool.filter((t) => OBSERVER_ALLOWED.has(t.name) && t.name !== "draft_plan");
  out.push(observerDraftPlan);
  return out;
}

/** Every distinct tool a server can register, with the profiles it appears in (the observer's `draft_plan` is a second tool of that name). */
export function allProfileTools(): Array<{ tool: ToolDef; profiles: Profile[] }> {
  const out: Array<{ tool: ToolDef; profiles: Profile[] }> = [];
  for (const p of PROFILES)
    for (const tool of toolsFor(p)) {
      const hit = out.find((x) => x.tool === tool);
      if (hit) hit.profiles.push(p);
      else out.push({ tool, profiles: [p] });
    }
  return out;
}

/** Every tool name of every profile, once. */
export function everyToolName(): string[] {
  return [...new Set(allProfileTools().map((x) => x.tool.name))];
}

export const EXECUTION_TOOLS: readonly string[] = EXECUTION_TOOL_NAMES;
export const HELPER_TOOLS: readonly string[] = HELPER_TOOL_NAMES;
