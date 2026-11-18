import type { NoticePreparationProblem } from './notice-preparation-problem';

/** Safe application errors and ASP.NET Core problem details. */
export interface ApiError {
  noticePreparation?: NoticePreparationProblem;
  code?: string;
  error?: string;
  detail?: string;
  title?: string;
}
