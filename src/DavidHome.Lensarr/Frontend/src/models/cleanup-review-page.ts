export interface CleanupReviewPage<T> {
  items: T[];
  hasMore: boolean;
  nextCursor: string | null;
  pageSize: number;
  totalCount: number;
  eligibleCount: number;
  generation: number;
  batchRevision: number;
  stale: boolean;
}
