import type { Readable } from "node:stream";

export class ManagedExit extends Error {
  constructor(readonly exitCode: number) { super(`Telegram managed process stopped (${exitCode}).`); }
}

/** No token, JSON or user content belongs on this channel; only stop/stop quiet are accepted. */
export function managedInput(input: Readable, controller: AbortController): { quiet: () => boolean; close(): void } {
  let buffer = "", quiet = false;
  const stop = () => controller.abort();
  const data = (chunk: Buffer | string) => {
    buffer += chunk.toString();
    if (Buffer.byteLength(buffer) > 256) { stop(); return; }
    let end: number;
    while ((end = buffer.indexOf("\n")) >= 0) {
      const line = buffer.slice(0, end).trim(); buffer = buffer.slice(end + 1);
      if (line === "stop quiet") quiet = true;
      if (line === "stop" || line === "stop quiet") stop();
    }
  };
  input.on("data", data); input.on("end", stop); input.on("error", stop); input.resume();
  if (input.readableEnded || input.destroyed) stop();
  return { quiet: () => quiet, close() { input.off("data", data); input.off("end", stop); input.off("error", stop); input.pause(); } };
}
