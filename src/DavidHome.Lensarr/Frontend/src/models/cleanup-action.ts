export interface CleanupAction {
  kind: 'delete' | 'unmonitor';
  connectionId: string;
  connectionName: string;
  provider: string;
  sourceItemId: string;
  status: string;
  attemptedAt: string | null;
  result: string | null;
}
