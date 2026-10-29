export interface CleanupCounts {
  active: number;
  history: number;
  ready: number;
  cancelled: number;
  completed: number;
  uncertain: number;
  pendingKeepRequests: number;
}
