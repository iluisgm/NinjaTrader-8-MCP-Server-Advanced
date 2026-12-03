import { readFileSync } from "node:fs";
import { join } from "node:path";

/** shared/vectors/wire, from src/fake or dist/fake (both three levels below the repo root). */
export const WIRE_DIR = join(import.meta.dirname, "..", "..", "..", "shared", "vectors", "wire");

const cache = new Map<string, unknown>();

/** A deep copy of a golden file's data (callers may modify it). */
export function golden<T = any>(name: string): T {
  if (!cache.has(name)) cache.set(name, JSON.parse(readFileSync(join(WIRE_DIR, `${name}.json`), "utf8")));
  return structuredClone(cache.get(name)) as T;
}
