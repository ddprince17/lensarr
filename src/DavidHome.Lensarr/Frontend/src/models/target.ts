import type { CleanupAction } from './cleanup-action';

export interface Target {
  itemKey: string;
  title: string;
  scopeKind?: 'wholeTitle' | 'season' | 'episode';
  episodeLabels?: string[];
  estimatedBytes: number | null;
  reason: string;
  status: string;
  result: string | null;
  actions: CleanupAction[];
}
