export interface CleanupReviewStatus {
  batchId: string;
  batchRevision: number;
  requestedGeneration: number;
  completedGeneration: number | null;
  status: string;
  phase: string;
  eligibleAt: string | null;
  checkedAt: string | null;
  expiresAt: string | null;
  waitRemainingSeconds: number;
  stale: boolean;
  canConfirm: boolean;
  totalCount: number;
  eligibleCount: number;
  reviewId: string | null;
}
