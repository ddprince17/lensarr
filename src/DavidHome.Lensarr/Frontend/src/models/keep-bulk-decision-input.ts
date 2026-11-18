import type { KeepDecision } from './keep-decision';
import type { KeepDecisionSelection } from './keep-decision-selection';

export interface KeepBulkDecisionInput {
  decision: KeepDecision;
  items: KeepDecisionSelection[];
}
