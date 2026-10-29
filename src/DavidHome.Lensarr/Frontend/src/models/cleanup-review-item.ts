import type { CleanupAction } from './cleanup-action';

export interface CleanupReviewItem {
  itemKey: string;
  title: string;
  eligible: boolean;
  reasons: string[];
  actions: CleanupAction[];
  kind: 'movie' | 'series';
  fileCount: number;
  estimatedBytes: number | null;
}
