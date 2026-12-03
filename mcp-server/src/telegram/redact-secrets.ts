/** Telegram errors must never expose credentials, including URL-encoded copies. */
export function redactSecrets(value: unknown, secrets: readonly string[] = []): string {
  let text = String(value instanceof Error ? value.message : value);
  for (const secret of secrets.filter(Boolean).sort((a, b) => b.length - a.length)) {
    for (const form of [secret, encodeURIComponent(secret)]) text = text.split(form).join("[REDACTED]");
  }
  return text.replace(/\b\d{6,}:[A-Za-z0-9:_-]{10,}/g, "[REDACTED]");
}

export function safeLogger(log: (line: string) => void, secrets: readonly string[]): (line: unknown) => void {
  return (line) => log(redactSecrets(line, secrets));
}
