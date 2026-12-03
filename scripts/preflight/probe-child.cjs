"use strict";
// Test-only native Node child. No bridge/session/config access or network calls.
const { createInterface } = require("node:readline");
const { spawn } = require("node:child_process");
const grandchild = process.argv[2] === "grandchild";
const input = createInterface({ input: process.stdin, crlfDelay: Infinity });
const emit = (event, extra = {}) => process.stdout.write(JSON.stringify({ event, ...extra }) + "\n");
let descendant, stopping = false;
function stop() {
  if (stopping) return;
  stopping = true;
  if (!descendant) process.exit(0);
  try { descendant.stdin.end("stop\n"); } catch {}
  descendant.once("close", () => process.exit(0));
  setTimeout(() => { try { descendant.kill(); } catch {} process.exit(1); }, 600);
}
// A parent/harness crash still has a bounded cleanup fallback. The grandchild deliberately
// ignores EOF: otherwise pipe closure could masquerade as kill-on-job-close containment.
setTimeout(stop, 20000);
input.on("close", () => { if (!grandchild) stop(); });
input.on("line", (line) => {
  if (line === "stop") return stop();
  if (grandchild) { if (line === "ping") emit("pong", { pid: process.pid }); return; }
  if (line === "confirm" && descendant) { descendant.stdin.write("ping\n"); return; }
  if (line !== "spawn" || descendant) return stop();
  descendant = spawn(process.execPath, [__filename, "grandchild"], { windowsHide: true, stdio: ["pipe", "pipe", "pipe"] });
  descendant.on("error", () => emit("error"));
  descendant.stderr.resume();
  const replies = createInterface({ input: descendant.stdout, crlfDelay: Infinity });
  replies.on("line", (text) => {
    try {
      const value = JSON.parse(text);
      if (value.pid !== descendant.pid) return stop();
      if (value.event === "ready") emit("grandchild", { pid: descendant.pid });
      else if (value.event === "pong") emit("confirmed", { pid: descendant.pid });
    } catch { stop(); }
  });
});
emit("ready", { pid: process.pid, node: process.versions.node });
