export interface BridgeSessionIdentity { pid: number; startedAt: string }
export interface BridgeEvent { seq: number; time: string; type: string; data: Record<string, unknown> }
export interface EventBatch { events: BridgeEvent[]; next: number; gap: boolean }
export interface BridgeStatus { switches: { agent: boolean }; features: { screenshot: boolean } }
export type Row = Record<string, unknown>;
export interface BridgePort {
  identity(): BridgeSessionIdentity;
  reset(): void;
  status(): Promise<BridgeStatus>;
  events(after?: number, waitMs?: number): Promise<EventBatch>;
  positions(): Promise<{ positions: Row[] }>;
  orders(): Promise<{ orders: Row[] }>;
  plans(): Promise<{ plans: Row[] }>;
  plan(id: string): Promise<{ plan: Row; history?: Row[] }>;
}
