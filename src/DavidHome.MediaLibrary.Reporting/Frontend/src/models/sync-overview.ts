import type { SyncConnection } from './sync-connection';
import type { SyncRun } from './sync-run';

export interface SyncOverview {
  running: boolean;
  queued: boolean;
  activeConnectionId: string | null;
  allConnectionsQueued: boolean;
  queuedConnectionIds: string[];
  retentionDays: number;
  connections: SyncConnection[];
  history: { items: SyncRun[]; total: number; page: number; pageSize: number };
}
