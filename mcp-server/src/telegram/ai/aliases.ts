/**
 * Account aliases for phone trading. Telegram privacy masks every observed account name as "account hidden", so the model could not tell two accounts apart.
 * In trade mode the model sees ACCT-1, ACCT-2…; the host maps them back. Real names never reach the model; the owner sees the alias plus the last four characters.
 */
export class AccountAliases {
  private names: string[] = [];
  /** Collects account names from any bridge result: `account` strings and `accounts[].name`. */
  observe(value: unknown): void {
    if (Array.isArray(value)) { for (const v of value) this.observe(v); return; }
    if (!value || typeof value !== "object") return;
    for (const [key, v] of Object.entries(value)) {
      if (key === "account" && typeof v === "string" && v) this.add(v);
      else if (key === "accounts" && Array.isArray(v)) { for (const row of v) if (row && typeof (row as any).name === "string") this.add((row as any).name); }
      else if (v && typeof v === "object") this.observe(v);
    }
  }
  private add(name: string): void { if (name && !this.names.includes(name) && this.names.length < 50) this.names.push(name); }
  aliasOf(name: string): string | undefined { const i = this.names.indexOf(name); return i < 0 ? undefined : `ACCT-${i + 1}`; }
  /** Real names become aliases (longest first, so one name inside another cannot half-match). */
  apply(text: string): string {
    let out = text;
    for (const name of [...this.names].sort((a, b) => b.length - a.length)) out = out.split(name).join(this.aliasOf(name)!);
    return out;
  }
  /** A top-level `account` alias in the model's read arguments becomes the real name. Unknown values pass through and fail at the bridge. */
  unalias(args: Record<string, unknown>): Record<string, unknown> {
    const account = args.account;
    if (typeof account !== "string") return args;
    const real = this.resolve(account);
    return real ? { ...args, account: real } : args;
  }
  resolve(alias: string): string | undefined {
    const m = /^ACCT-(\d+)$/i.exec(alias.trim());
    return m ? this.names[Number(m[1]) - 1] : undefined;
  }
  /** For text shown to the owner: ACCT-1 becomes "ACCT-1 …m101" (names of four characters or fewer stay as the alias). */
  display(text: string): string {
    return text.replace(/ACCT-(\d+)(?![\d])/g, (match, n) => { const name = this.names[Number(n) - 1]; return name && name.length > 4 ? `${match} …${name.slice(-4)}` : match; });
  }
  clear(): void { this.names = []; }
}
