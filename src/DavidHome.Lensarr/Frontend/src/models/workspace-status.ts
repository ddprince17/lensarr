import type { CleanupCounts } from './cleanup-counts';

export interface WorkspaceStatus {
  cleanupCounts: CleanupCounts | null;
  running: boolean;
  error: string | null;
  syncRunning: boolean;
  syncQueued: boolean;
  activeConnection: string | null;
  syncFailureCount: number;
  lastSuccessfulSync: string | null;
}
