import type { Batch } from './batch';
import type { Candidate } from './candidate';
import type { KeepRequest } from './keep-request';
import type { Policy } from './policy';
export interface CleanupState {
  policy: Policy;
  selected: Set<string>;
  candidates: Candidate[];
  batches: Batch[];
  keepRequests: KeepRequest[];
  showBlocked: boolean;
  search: string;
  page: number;
  pageSize: number;
  tab: string;
}
