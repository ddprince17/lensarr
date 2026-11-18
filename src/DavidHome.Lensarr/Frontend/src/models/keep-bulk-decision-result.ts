import type { KeepDecision } from './keep-decision';
import type { KeepRequest } from './keep-request';

export interface KeepBulkDecisionResult {
  items: KeepRequest[];
  selected: number;
  changed: number;
  unchanged: number;
  decision: KeepDecision;
}
