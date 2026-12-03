import { z } from "zod";

/** Wire Time (API.md §3): ISO-8601 with an offset. */
export const Time = z
  .string()
  .regex(/^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}(:\d{2}(\.\d{1,3})?)?(Z|[+-]\d{2}:\d{2})$/, "ISO-8601 time with an offset, e.g. 2026-09-26T09:31:00.000-04:00");

export const ChartId = z.string().regex(/^c\d+$/, "a chartId from list_charts, e.g. c1");

export const enc = encodeURIComponent;
