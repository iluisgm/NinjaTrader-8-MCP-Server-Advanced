import { afterAll, beforeAll, describe, expect, test } from "vitest";
import { expectEnvelopeOk, expectError, get, openTarget, send, type Target } from "./helpers.js";

/**
 * Platform settings (API.md §5.7, T-057). Read-only unless an allow-list exists; this suite never approves or applies
 * anything (no route can). Until the owner picks an allow-list (T-055) every settings route answers 501 UNSUPPORTED.
 */
let t: Target;
beforeAll(async () => {
  t = await openTarget();
});
afterAll(async () => {
  await t.close();
});

describe("settings", () => {
  test("settings: without an allow-list → 501 UNSUPPORTED; otherwise the §5.7 shapes", async () => {
    const r = await get(t, "/v1/settings");
    if (r.status === 501) {
      expectError(r, 501, "UNSUPPORTED");
      expectError(await get(t, "/v1/settings/proposals"), 501, "UNSUPPORTED");
      expectError(await send(t, "POST", "/v1/settings/proposals", { kind: "option", key: "option.x", value: "1", reason: "contract" }), 501, "UNSUPPORTED");
      return;
    }
    const data = expectEnvelopeOk(r);
    for (const s of data.settings) expect(Object.keys(s).filter((k) => k !== "options")).toEqual(["kind", "key", "label", "type", "value"]);
    expectError(await get(t, "/v1/settings?kind=font"), 400, "INVALID_ARGUMENT");
    expect(Array.isArray(expectEnvelopeOk(await get(t, "/v1/settings/proposals?status=all")).proposals)).toBe(true);
  });
});
