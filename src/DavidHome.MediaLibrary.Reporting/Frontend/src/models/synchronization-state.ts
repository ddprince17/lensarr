import type { SyncOverview } from './sync-overview';
import type { SyncRun } from './sync-run';

export interface SynchronizationState {
  overview: SyncOverview | null;
  connectionId: string;
  outcome: string;
  detailId: string | null;
  detail: SyncRun | null;
  detailLoading: boolean;
  detailError: string;
}
