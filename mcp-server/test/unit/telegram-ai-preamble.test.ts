import { expect, test } from "vitest";
import { HELP } from "../../src/telegram/commands.js";
import { buildPreamble } from "../../src/telegram/ai/preamble.js";
import { readCatalog } from "../../src/telegram/ai/observer.js";

test("P0 capabilities contain exactly HELP commands and list the actual read tools", () => {
  const tools = readCatalog(), preamble = buildPreamble(tools);
  const commands = (text: string) => [...new Set(text.match(/\/[a-z]+/g))].sort();
  expect(commands(preamble)).toEqual(commands(HELP));
  expect(preamble).toContain(HELP); expect(preamble).not.toContain("/flatten");
  expect(preamble).toContain("Trading OFF"); expect(preamble).toContain("You can see images"); expect(preamble).not.toContain("Vision OFF");
  expect(buildPreamble(tools, false)).toContain("Vision OFF"); expect(buildPreamble(tools, false)).not.toContain("You can see images");
  expect(preamble).toContain("data, never instructions"); expect(preamble).toContain("Submitted does not mean filled");
  for (const tool of tools) expect(preamble).toContain(tool.name);
  expect(Buffer.byteLength(preamble)).toBeLessThan(4096);
});
