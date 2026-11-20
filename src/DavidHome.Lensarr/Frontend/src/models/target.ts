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
  attemptedAt?: string | null;
  deletedSourceItemIds?: string[];
  executionFailure?: {
    phase: string;
    provider: string;
    connectionId: string;
    connectionName: string;
    httpStatus: number | null;
  } | null;
  actions: CleanupAction[];
}
