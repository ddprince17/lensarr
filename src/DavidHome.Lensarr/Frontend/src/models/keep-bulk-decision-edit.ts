import type { KeepBulkDecisionResult } from './keep-bulk-decision-result';
import type { KeepDecision } from './keep-decision';
import type { KeepRequest } from './keep-request';

export interface KeepBulkDecisionEdit {
  decision: KeepDecision;
  requests: KeepRequest[];
  returnFocus: HTMLElement;
  onSave: (requests: KeepRequest[], decision: KeepDecision) => Promise<KeepBulkDecisionResult>;
  onSaved: (result: KeepBulkDecisionResult) => void;
  onConflict: (affectedIds: string[]) => number;
  focusAfterConflict: () => void;
}
