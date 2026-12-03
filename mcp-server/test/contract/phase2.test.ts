import { afterAll, beforeAll, describe, expect, test } from "vitest";
import { expectEnvelopeOk, expectError, get, openTarget, send, type Target } from "./helpers.js";

/**
 * Phase 2 (drawings, API.md §5.5). It WRITES, so it runs only with CONTRACT_ALLOW_WRITES=1, and removes what it drew.
 * On the real bridge it never deletes a hand drawing: it only checks that deleting one without a code is refused.
 */
const WRITES = process.env.CONTRACT_ALLOW_WRITES === "1";
const d = WRITES ? describe : describe.skip;

let t: Target;
let chartId: string | undefined;
const start = new Date(Date.now() - 1000).toISOString();

beforeAll(async () => {
  if (!WRITES) return;
  t = await openTarget();
  const charts = expectEnvelopeOk(await get(t, "/v1/charts")).charts as any[];
  chartId = charts.find((c) => c.helper === "ready")?.chartId;
});

afterAll(async () => {
  if (!WRITES) return;
  if (chartId) {
    // Safety net: remove anything this run drew, even after a failed test.
    const left = await send(t, "POST", "/v1/drawings/delete", { filter: { owner: "agent", createdAfter: start } });
    if (left.status !== 200) console.warn("phase2 cleanup:", JSON.stringify(left.body).slice(0, 200));
  }
  t.fake?.drawings.seed();
  await t.close();
});

d("phase2 drawings", () => {
  test("phase2: create zone → list → moveTicks → delete by filter (dry run, then real)", async () => {
    if (!chartId) return;
    const z = expectEnvelopeOk(await send(t, "POST", "/v1/drawings", { chartId, kind: "zone", top: 20150, bottom: 20140, label: "contract test" }));
    expect(z.tag).toMatch(/^AB_Z_\d{4}$/);
    expect(z.owner).toBe("agent");

    const listed = expectEnvelopeOk(await get(t, `/v1/charts/${chartId}/drawings?owner=agent`)).drawings as any[];
    expect(listed.map((x) => x.tag)).toContain(z.tag);

    const moved = expectEnvelopeOk(await send(t, "PATCH", `/v1/drawings/${z.tag}`, { moveTicks: 2 }));
    expect(moved.top).toBeGreaterThan(z.top);
    expect(moved.top - z.top).toBeCloseTo(moved.bottom - z.bottom, 8);

    const filter = { chartId, owner: "agent", createdAfter: start };
    const dry = expectEnvelopeOk(await send(t, "POST", "/v1/drawings/delete", { filter, dryRun: true }));
    expect(dry.wouldDelete.map((i: any) => i.tag)).toContain(z.tag);
    expect(dry.confirmId).toBeUndefined(); // agent drawings only: no code needed

    const del = expectEnvelopeOk(await send(t, "POST", "/v1/drawings/delete", { filter }));
    expect(del.deleted).toContain(z.tag);
    const after = expectEnvelopeOk(await get(t, `/v1/charts/${chartId}/drawings?owner=agent`)).drawings as any[];
    expect(after.map((x) => x.tag)).not.toContain(z.tag);
  });

  test("phase2: a tool drawing (line) → moveTicks → delete (D-034)", async () => {
    if (!chartId) return;
    const bars = expectEnvelopeOk(await get(t, `/v1/charts/${chartId}/bars?count=10`)).bars as any[];
    if (bars.length < 5) return;
    const a = [{ time: bars[0][0], price: bars[0][3] }, { time: bars[4][0], price: bars[4][2] }];
    const d = expectEnvelopeOk(await send(t, "POST", "/v1/drawings", { chartId, kind: "line", anchors: a, label: "contract test" }));
    expect(d.tag).toMatch(/^AB_D_\d{4}$/);
    expect(d.anchors).toHaveLength(2);
    const m = expectEnvelopeOk(await send(t, "PATCH", `/v1/drawings/${d.tag}`, { moveTicks: 2 }));
    expect(m.anchors[0].price).toBeGreaterThan(d.anchors[0].price);
    expect(expectEnvelopeOk(await send(t, "POST", "/v1/drawings/delete", { tags: [d.tag] })).deleted).toEqual([d.tag]);
  });

  test("phase2: validation → 400 with details.field", async () => {
    if (!chartId) return;
    const r = await send(t, "POST", "/v1/drawings", { chartId, kind: "zone", top: 20140, bottom: 20150 });
    expectError(r, 400, "INVALID_ARGUMENT");
    expect(r.body.error.details.field).toBe("top");
  });

  test("phase2: an indicator drawing can never be deleted (403)", async () => {
    if (!chartId) return;
    const all = expectEnvelopeOk(await get(t, `/v1/charts/${chartId}/drawings?owner=indicator`)).drawings as any[];
    if (!all.length) return; // nothing to test on this chart
    expectError(await send(t, "POST", "/v1/drawings/delete", { tags: [all[0].tag] }), 403, "INDICATOR_DRAWING");
  });

  test("phase2: a hand drawing needs a dry-run confirmId (the real delete runs only on the fake)", async () => {
    if (!chartId) return;
    const users = expectEnvelopeOk(await get(t, `/v1/charts/${chartId}/drawings?owner=user`)).drawings as any[];
    if (!users.length) return;
    const tags = [users[0].tag];
    expectError(await send(t, "POST", "/v1/drawings/delete", { tags }), 409, "CONFIRMATION_REQUIRED");
    if (!t.fake) return; // never delete the trader's own drawing on the real bridge
    const dry = expectEnvelopeOk(await send(t, "POST", "/v1/drawings/delete", { tags, dryRun: true }));
    expect(dry.confirmId).toMatch(/^d_/);
    const del = expectEnvelopeOk(await send(t, "POST", "/v1/drawings/delete", { tags, confirmId: dry.confirmId }));
    expect(del.deleted).toEqual(tags);
    t.fake.drawings.seed(); // the fake restores it
  });

  // D-070. A real bridge built before the painter (DC-3) answers 501 "Not implemented yet" for the route and 400 for
  // style.outlineOpacity; the test then says so and passes, so it never hides a missing feature behind a green run.
  test("phase2: outlineOpacity is set independently of opacity (D-070)", async () => {
    if (!chartId) return;
    const r = await send(t, "POST", "/v1/drawings", { chartId, kind: "zone", top: 20150, bottom: 20140, label: "contract test", style: { opacity: 8, outlineOpacity: 30 } });
    if (r.status === 400 && r.body?.error?.details?.field === "style.outlineOpacity" && !t.fake) {
      console.warn("phase2: this bridge predates D-070 (no style.outlineOpacity); skipped");
      return;
    }
    const z = expectEnvelopeOk(r);
    expect(z.style.opacity).toBe(8);
    expect(z.style.outlineOpacity).toBe(30);
    const p = expectEnvelopeOk(await send(t, "PATCH", `/v1/drawings/${z.tag}`, { style: { opacity: 12 } }));
    expect(p.style.opacity).toBe(12);
    expect(p.style.outlineOpacity).toBe(30);
    const line = await send(t, "POST", "/v1/drawings", { chartId, kind: "hline", price: 20070, label: "contract test", style: { outlineOpacity: 50 } });
    expectError(line, 400, "INVALID_ARGUMENT");
    expect(line.body.error.details.field).toBe("style.outlineOpacity");
    expect(expectEnvelopeOk(await send(t, "POST", "/v1/drawings/delete", { tags: [z.tag] })).deleted).toEqual([z.tag]);
  });

  test("phase2: hide on one chart, inherit, show; list keeps the drawing (D-070)", async () => {
    if (!chartId) return;
    const z = expectEnvelopeOk(await send(t, "POST", "/v1/drawings", { chartId, kind: "zone", scope: "instrument", top: 20150, bottom: 20140, label: "contract test" }));
    try {
      const hid = await send(t, "POST", "/v1/drawings/display", { tags: [z.tag], visible: false, onChart: chartId });
      if (hid.status === 501 && !t.fake) {
        expectError(hid, 501, "UNSUPPORTED");
        console.warn("phase2: this bridge has no display route yet (DC-3); skipped");
        return;
      }
      const a = expectEnvelopeOk(hid);
      expect(a.scope).toBe("chart");
      expect(a.changed).toBe(1);
      expect(Array.isArray(a.affectedPlans)).toBe(true);   // D-070 item 5: always present, possibly empty
      expect(Array.isArray(a.affectedAlerts)).toBe(true);
      const key = a.appliedTo.chartKey as string;
      const listed = (expectEnvelopeOk(await get(t, `/v1/charts/${chartId}/drawings?owner=agent`)).drawings as any[]).find((x) => x.tag === z.tag);
      expect(listed.display.visible).toBe(true);
      expect(listed.display.overrides[key]).toEqual({ visible: false });
      expect(expectEnvelopeOk(await send(t, "POST", "/v1/drawings/display", { tags: [z.tag], visible: false, onChart: chartId })).changed).toBe(0);
      const back = expectEnvelopeOk(await send(t, "POST", "/v1/drawings/display", { tags: [z.tag], visible: "inherit", onChart: chartId }));
      expect(back.updated[0].display.overrides).toEqual({});
      const all = expectEnvelopeOk(await send(t, "POST", "/v1/drawings/display", { tags: [z.tag], visible: false }));
      expect(all.scope).toBe("drawing");
      expect(expectEnvelopeOk(await send(t, "POST", "/v1/drawings/display", { tags: [z.tag], visible: true })).updated[0].display.visible).toBe(true);
      expectError(await send(t, "POST", "/v1/drawings/display", { tags: [z.tag] }), 400, "INVALID_ARGUMENT");
      expectError(await send(t, "POST", "/v1/drawings/display", { tags: [z.tag], visible: "inherit" }), 400, "INVALID_ARGUMENT");
    } finally {
      await send(t, "POST", "/v1/drawings/delete", { tags: [z.tag] });
    }
  });
});
