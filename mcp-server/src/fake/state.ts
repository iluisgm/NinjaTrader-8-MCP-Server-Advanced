/** In-memory state of the fake bridge: an event buffer with long-poll (API.md §5.4) and a request counter. */
export interface FakeEvent {
  seq: number;
  time: string;
  type: string;
  data: unknown;
}

export const EVENT_TYPES = [
  "bar.closed",
  "execution",
  "position.changed",
  "order.changed",
  "connection.changed",
  "helper.changed",
  "drawing.changed",
  "plan.changed",
  "setting.proposal.changed",
  "alert.triggered",
  "action.changed", // DRAFT D-064: the state of an execution request changed (API.md §5.11)
] as const;

export class FakeState {
  readonly events: FakeEvent[] = [];
  seq = 0;
  requestCount = 0;
  private waiters: Array<() => void> = [];

  /** A restart of the bridge (test hook): the buffer and the counter start again, so an old cursor answers gap: true. */
  resetForRestart(): void {
    this.events.length = 0;
    this.seq = 0;
  }

  emit(type: string, data: unknown, time = new Date().toISOString()): number {
    this.seq++;
    this.events.push({ seq: this.seq, time, type, data });
    if (this.events.length > 5000) this.events.shift();
    const w = this.waiters;
    this.waiters = [];
    w.forEach((f) => f());
    return this.seq;
  }

  async query(after: number | undefined, types: string[] | undefined, waitMs: number): Promise<{ events: FakeEvent[]; next: number; gap: boolean }> {
    if (after === undefined) return { events: [], next: this.seq, gap: false };
    if (after > this.seq) return { events: [], next: this.seq, gap: true }; // cursor from an earlier bridge
    const deadline = Date.now() + waitMs;
    for (;;) {
      const found = this.events.filter((e) => e.seq > after && (!types || types.length === 0 || types.includes(e.type)));
      const oldest = this.events.length ? this.events[0].seq : this.seq + 1;
      const gap = after < oldest - 1;
      const left = deadline - Date.now();
      if (found.length > 0 || left <= 0) return { events: found, next: Math.max(this.seq, after), gap };
      await new Promise<void>((resolve) => {
        const t = setTimeout(resolve, left);
        this.waiters.push(() => {
          clearTimeout(t);
          resolve();
        });
      });
    }
  }
}
