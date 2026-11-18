export interface NoticeRecipientSummary {
  total: number;
  eligible: number;
  heldReview: number;
  heldBlocked: number;
  excludable: number;
  existing: number;
  existingNeedsReview: number;
  notNotified?: number;
  notNotifiedReasons?: Record<string, number>;
  alreadyPrepared?: number;
}
