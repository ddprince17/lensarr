export interface WorkspaceStatus {
  running: boolean;
  error: string | null;
  syncRunning: boolean;
  syncQueued: boolean;
  activeConnection: string | null;
  syncFailureCount: number;
  lastSuccessfulSync: string | null;
}
