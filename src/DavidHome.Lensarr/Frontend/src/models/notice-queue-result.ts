export interface NoticeQueueResult {
  queued: number;
  excludedSystem: number;
  excludedMissingEmail: number;
  alreadyPrepared: number;
  reviewRequired: boolean;
  heldReview: number;
  heldBlocked: number;
  excludedNoSend: number;
  notNotified: number;
  existingNeedsReview: number;
}
