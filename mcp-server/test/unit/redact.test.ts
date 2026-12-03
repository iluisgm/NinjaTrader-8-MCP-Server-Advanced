import { readdirSync, readFileSync } from "node:fs";
import { join } from "node:path";
import { describe, expect, test } from "vitest";
import { scrub } from "../../src/redact.js";
import { VECTORS } from "./helpers.js";

const dir = join(VECTORS, "redaction");
const files = readdirSync(dir).filter((f) => f.endsWith(".json")).sort();

describe("redaction vectors (shared with C#)", () => {
  test("at least 8 vectors", () => expect(files.length).toBeGreaterThanOrEqual(8));
  test.each(files)("%s", (f) => {
    const v = JSON.parse(readFileSync(join(dir, f), "utf8"));
    const r = scrub(v.input);
    expect(r.value).toEqual(v.expected);
    expect(r.count).toBe(v.count);
  });
});
