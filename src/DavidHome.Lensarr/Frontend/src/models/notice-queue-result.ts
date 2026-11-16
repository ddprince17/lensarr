export interface NoticeQueueResult {
  queued: number;
  excludedSystem: number;
  excludedMissingEmail: number;
  alreadyPrepared: number;
  reviewRequired: boolean;
}
