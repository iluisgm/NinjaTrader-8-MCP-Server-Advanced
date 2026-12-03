/**
 * Settings rules shared by the fake bridge and nt8bridge-apply (API.md §5.7): the same checks as core SettingsAllowList
 * and SettingEntry.Check. A connection, account, password, user or provider path can never be on the allow-list.
 */

export class SettingsError extends Error {
  constructor(
    public status: number,
    public code: string,
    message: string,
    public details?: unknown,
  ) {
    super(message);
  }
}

export interface SettingEntry {
  kind: "option" | "hotkey";
  key: string;
  label: string;
  file: "Config.xml" | "UI.xml";
  xpath: string;
  type: "bool" | "int" | "double" | "enum" | "string" | "hotkey";
  options?: string[];
}

export interface Proposal {
  proposalId: string;
  kind: string;
  key: string;
  from: string | null;
  to: string;
  reason: string | null;
  status: "proposed" | "approved" | "rejected" | "superseded" | "applied" | "failed";
  createdAt: number;
  decidedAt: number | null;
  appliedAt: number | null;
  error: string | null;
}

const DENIED = /connection|account|password|user|provider/i;
const XPATH = /^(\/[A-Za-z_][A-Za-z0-9_.-]*)+$/;
const HOTKEY =
  /^(None|((Ctrl|Alt|Shift|Win)\+)*([A-Z]|[0-9]|F([1-9]|1[0-9]|2[0-4])|Space|Enter|Tab|Escape|Delete|Insert|Home|End|PageUp|PageDown|Up|Down|Left|Right|OemPlus|OemMinus|OemComma|OemPeriod))$/;
export const STATUSES = ["proposed", "approved", "rejected", "superseded", "applied", "failed"];
export const MAX_OPEN = 50;
export const MAX_REASON = 500;

export const bad = (field: string, message: string) => new SettingsError(400, "INVALID_ARGUMENT", message, { field });

/** The allow-list's own checks (core SettingsAllowList.Parse): a bad entry makes the whole list invalid. */
export function checkAllowList(entries: SettingEntry[]): SettingEntry[] {
  const keys = new Set<string>();
  for (const e of entries) {
    if (!XPATH.test(e.xpath) || DENIED.test(e.xpath) || DENIED.test(e.key)) throw new Error(`entry ${e.key}: not allowed on the allow-list`);
    if (e.type === "enum" && !(e.options && e.options.length > 0)) throw new Error(`entry ${e.key}: an enum needs options`);
    if (keys.has(e.key)) throw new Error(`duplicate key ${e.key}`);
    keys.add(e.key);
  }
  return entries;
}

/** The value normalised for the entry's type (core SettingEntry.Check). */
export function checkValue(e: SettingEntry, value: string): string {
  switch (e.type) {
    case "bool":
      if (value === "true" || value === "false") return value;
      throw bad("value", `${e.key} takes true or false.`);
    case "int":
      if (/^[-+]?\d+$/.test(value) && Number.isSafeInteger(Number(value))) return String(Number(value));
      throw bad("value", `${e.key} takes a whole number.`);
    case "double": {
      const d = Number(value);
      if (value.trim() !== "" && Number.isFinite(d)) return String(d);
      throw bad("value", `${e.key} takes a number.`);
    }
    case "enum":
      if (e.options?.includes(value)) return value;
      throw bad("value", `${e.key} takes one of: ${(e.options ?? []).join(", ")}.`);
    case "hotkey":
      if (HOTKEY.test(value)) return value;
      throw bad("value", `${e.key} takes a key like Ctrl+H, Alt+Shift+F5 or None.`);
    default:
      if (value.length <= 200 && !/[\r\n<>]/.test(value)) return value;
      throw bad("value", `${e.key} takes one line of text, at most 200 characters, without < or >.`);
  }
}
