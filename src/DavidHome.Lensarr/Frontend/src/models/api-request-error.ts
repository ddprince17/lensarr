import type { NoticePreparationProblem } from './notice-preparation-problem';
import type { KeepDecisionConflict } from './keep-decision-conflict';
import type { CleanupPlanConflict } from './cleanup-plan-conflict';

/** A safe server message with transport status for scoped recovery controls. */
export class ApiRequestError extends Error {
  constructor(
    readonly status: number,
    message: string,
    readonly noticePreparation?: NoticePreparationProblem,
    readonly keepDecision?: KeepDecisionConflict,
    readonly cleanupPlans?: CleanupPlanConflict[],
  ) {
    super(message);
    this.name = 'ApiRequestError';
  }
}
