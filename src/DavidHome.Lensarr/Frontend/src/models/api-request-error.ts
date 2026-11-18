import type { NoticePreparationProblem } from './notice-preparation-problem';

/** A safe server message with transport status for scoped recovery controls. */
export class ApiRequestError extends Error {
  constructor(
    readonly status: number,
    message: string,
    readonly noticePreparation?: NoticePreparationProblem,
  ) {
    super(message);
    this.name = 'ApiRequestError';
  }
}
