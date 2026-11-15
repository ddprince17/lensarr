import type { CleanupCounts } from './cleanup-counts';
import type { SyncProgress } from './sync-progress';

export interface WorkspaceStatus {
  cleanupCounts: CleanupCounts | null;
  running: boolean;
  error: string | null;
  syncRunning: boolean;
  syncQueued: boolean;
  syncProgress?: SyncProgress | null;
  activeConnection: string | null;
  syncFailureCount: number;
  lastSuccessfulSync: string | null;
}
