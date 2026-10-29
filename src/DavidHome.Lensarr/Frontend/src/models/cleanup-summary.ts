import type { CleanupCounts } from './cleanup-counts';

export interface CleanupSummary {
  counts: CleanupCounts;
  noticeDays: number;
  requireNotices: boolean;
  smtpConfigured: boolean;
}
