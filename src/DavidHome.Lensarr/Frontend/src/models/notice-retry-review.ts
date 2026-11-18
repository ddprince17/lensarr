import type { NoticeRetryItem } from './notice-retry-item';
export interface NoticeRetryReview {
  batchId: string;
  revision: number;
  items: NoticeRetryItem[];
  eligibleCount: number;
  blockedCount: number;
  remainingFailedCount: number;
  nextAfterId: string | null;
  fingerprint: string;
}
