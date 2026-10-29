import type { CleanupReviewItem } from './cleanup-review-item';

export interface CleanupExecutionReview {
  id: string;
  batchId: string;
  createdAt: string;
  expiresAt: string;
  items: CleanupReviewItem[];
}
