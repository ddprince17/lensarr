import type { Batch } from './batch';
import type { KeepRequest } from './keep-request';
import type { Policy } from './policy';
import type { CleanupSummary } from './cleanup-summary';
import type { CleanupExecutionReview } from './cleanup-execution-review';
import type { TvViewMode } from './tv-view-mode';
export interface CleanupState {
  policy: Policy;
  selected: Set<string>;
  batches: Batch[];
  history: Batch[];
  activeStatus: string;
  historyStatus: string;
  summary: CleanupSummary | null;
  actionBatch: Batch | null;
  noticeDays: number;
  readyEmail: string;
  notifyByEmail: boolean;
  executionReview: CleanupExecutionReview | null;
  reviewLoading: boolean;
  executionConfirmation: string;
  keepRequests: KeepRequest[];
  showBlocked: boolean;
  view: TvViewMode;
  search: string;
  tab: string;
}
