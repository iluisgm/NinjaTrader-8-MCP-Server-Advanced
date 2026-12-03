import type { ToolDef } from "./registry.js";
import { accountTools } from "./accounts.js";
import { alertTools } from "./alerts.js";
import { chartTools } from "./charts.js";
import { controlTools } from "./control.js";
import { drawingTools } from "./drawings.js";
import { eventTools } from "./events.js";
import { instrumentTools } from "./instrument.js";
import { OUTPUT_SCHEMAS } from "./outputs.js";
import { planTools } from "./plans.js";
import { settingsTools } from "./settings.js";
import { statusTools } from "./status.js";
import { switchTools } from "./switches.js";

/** Every tool the server registers, each read tool with its output schema. */
export function allTools(): ToolDef[] {
  return [...statusTools, ...chartTools, ...instrumentTools, ...accountTools, ...eventTools, ...drawingTools, ...controlTools, ...settingsTools, ...planTools, ...alertTools, ...switchTools].map(
    (t) => (OUTPUT_SCHEMAS[t.name] ? { ...t, outputSchema: OUTPUT_SCHEMAS[t.name] } : t),
  );
}
