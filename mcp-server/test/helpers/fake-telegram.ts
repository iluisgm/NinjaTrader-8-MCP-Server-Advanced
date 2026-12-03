import { createServer, type Server } from "node:http";
import type { AddressInfo } from "node:net";

export const TEST_BOT_TOKEN = ["123456789", "TEST", "not-a-real-token"].join(":");
export interface ScriptedReply { status?: number; result?: unknown; error?: unknown; delayMs?: number; disconnect?: boolean }
export class FakeTelegram {
  readonly calls: Array<{ method: string; body: any }> = [];
  readonly updates: any[] = [];
  readonly replies = new Map<string, ScriptedReply[]>();
  /** Files served at /file/bot<token>/<path>; getFile answers with the same path. */
  readonly files = new Map<string, Buffer>();
  baseUrl = "";
  private server?: Server;
  private nextMessage = 0;
  async start(): Promise<this> {
    this.server = createServer(async (req, res) => {
      const chunks: Buffer[] = [];
      for await (const chunk of req) chunks.push(Buffer.from(chunk));
      const method = req.url?.split("/").at(-1) ?? "";
      if (req.method === "GET" && req.url?.startsWith(`/file/bot${TEST_BOT_TOKEN}/`)) {
        const file = this.files.get(req.url.slice(`/file/bot${TEST_BOT_TOKEN}/`.length));
        if (!file) { res.writeHead(404).end(); return; }
        res.writeHead(200, { "Content-Length": file.length }).end(file); return;
      }
      if (!req.url?.startsWith(`/bot${TEST_BOT_TOKEN}/`)) { res.writeHead(401).end(); return; }
      const raw = Buffer.concat(chunks).toString("utf8");
      const body = req.headers["content-type"]?.includes("application/json") ? JSON.parse(raw || "{}") : raw;
      this.calls.push({ method, body });
      const reply = this.replies.get(method)?.shift();
      if (reply?.disconnect) { req.socket.destroy(); return; }
      if (reply?.delayMs) await new Promise((resolve) => setTimeout(resolve, reply.delayMs));
      const status = reply?.status ?? 200;
      const result = reply && "result" in reply ? reply.result : this.defaultReply(method, body);
      res.writeHead(status, { "Content-Type": "application/json" });
      res.end(JSON.stringify(status >= 400 ? { ok: false, error_code: status, ...reply?.error as object } : { ok: true, result }));
    });
    await new Promise<void>((resolve, reject) => { this.server!.once("error", reject); this.server!.listen(0, "127.0.0.1", resolve); });
    this.baseUrl = `http://127.0.0.1:${(this.server.address() as AddressInfo).port}`;
    return this;
  }
  script(method: string, ...replies: ScriptedReply[]): void { this.replies.set(method, replies); }
  private defaultReply(method: string, body: any): unknown {
    if (method === "getMe") return { id: 99, username: "FakeBridgeBot", is_bot: true };
    if (method === "getChat") return { id: body.chat_id, type: body.chat_id < 0 ? "supergroup" : "private", is_forum: body.chat_id < 0 };
    if (method === "getChatMember") return { status: "member" };
    if (method === "getChatMemberCount") return 3;
    if (method === "getFile") return { file_id: body.file_id, file_size: this.files.get(String(body.file_id))?.length, file_path: String(body.file_id) };
    if (method === "getUpdates") return this.updates.filter((u) => u.update_id >= (body.offset ?? 0));
    if (method.startsWith("send") || method === "editMessageText") return { message_id: ++this.nextMessage, date: 0, chat: { id: body.chat_id, type: "private" } };
    return true;
  }
  async close(): Promise<void> {
    this.server?.closeAllConnections();
    await new Promise<void>((resolve) => this.server ? this.server.close(() => resolve()) : resolve());
  }
}
