import type { CursorPage } from './cursor-page';
import type { SyncConnection } from './sync-connection';
import type { SyncRun } from './sync-run';
import type { SyncProgress } from './sync-progress';

export interface SyncOverview {
  running: boolean;
  queued: boolean;
  activeConnectionId: string | null;
  progress?: SyncProgress | null;
  allConnectionsQueued: boolean;
  queuedConnectionIds: string[];
  retentionDays: number;
  connections: SyncConnection[];
  history: CursorPage<SyncRun>;
}
