export interface NoticeRetryQueueResult {
  queued: number;
  blocked: number;
  remainingFailedCount: number;
  nextAfterId: string | null;
}
