import type { CursorPage } from './cursor-page';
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
  history: CursorPage<SyncRun>;
}
