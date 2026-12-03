/** Layer 3 of credential redaction (API.md §7.3): same key rule as the bridge's Redactor. */
export const SENSITIVE_KEY =
  /^(pass(word)?|pwd|secret|token|api[-_]?key|access[-_]?key|user(name)?|login|credential|auth(orization)?)$/i;

export const PLACEHOLDER = "[REDACTED]";

export function scrub(value: unknown): { value: unknown; count: number } {
  let count = 0;
  const walk = (v: unknown): unknown => {
    if (Array.isArray(v)) return v.map(walk);
    if (v !== null && typeof v === "object") {
      const out: Record<string, unknown> = {};
      for (const [k, x] of Object.entries(v as Record<string, unknown>)) {
        if (SENSITIVE_KEY.test(k)) {
          count++;
          out[k] = PLACEHOLDER;
        } else out[k] = walk(x);
      }
      return out;
    }
    return v;
  };
  const value2 = walk(value);
  return { value: value2, count };
}
