import type { CleanupAction } from './cleanup-action';

export interface CleanupReviewItem {
  position: number;
  actionCount: number;
  episodeCount: number;
  itemKey: string;
  title: string;
  scopeKind?: 'wholeTitle' | 'season' | 'episode';
  episodeLabels?: string[];
  eligible: boolean;
  reasons: string[];
  actions: CleanupAction[];
  kind: 'movie' | 'series';
  fileCount: number;
  estimatedBytes: number | null;
}
