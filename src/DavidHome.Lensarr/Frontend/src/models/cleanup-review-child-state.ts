import type { CleanupReviewPage } from './cleanup-review-page';

export interface CleanupReviewChildState<T> {
  page: CleanupReviewPage<T> | null;
  cursors: (string | null)[];
  index: number;
  loading: boolean;
}
