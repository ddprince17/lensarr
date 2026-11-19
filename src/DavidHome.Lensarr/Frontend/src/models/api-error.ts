import type { NoticePreparationProblem } from './notice-preparation-problem';
import type { KeepDecisionConflict } from './keep-decision-conflict';
import type { CleanupPlanConflict } from './cleanup-plan-conflict';

/** Safe application errors and ASP.NET Core problem details. */
export interface ApiError {
  noticePreparation?: NoticePreparationProblem;
  keepDecision?: KeepDecisionConflict;
  cleanupPlans?: CleanupPlanConflict[];
  code?: string;
  error?: string;
  detail?: string;
  title?: string;
}
