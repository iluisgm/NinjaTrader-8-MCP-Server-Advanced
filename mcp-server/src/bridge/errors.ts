/** An error from the bridge (API.md §4) or from the MCP server itself (TOOLS.md §0). */
export class BridgeError extends Error {
  constructor(
    public readonly code: string,
    message: string,
    public readonly retryable = false,
    public readonly details?: unknown,
  ) {
    super(message);
    this.name = "BridgeError";
  }
}

export const UNREACHABLE_MESSAGE = "NinjaTrader with the Agent Bridge AddOn is not running.";
