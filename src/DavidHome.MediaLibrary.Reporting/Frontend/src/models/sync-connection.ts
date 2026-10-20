import type { SyncRun } from './sync-run';

export interface SyncConnection {
  id: string;
  name: string;
  kind: string;
  enabled: boolean;
  lastSuccessfulSync: string | null;
  error: string | null;
  lastRun: SyncRun | null;
}
