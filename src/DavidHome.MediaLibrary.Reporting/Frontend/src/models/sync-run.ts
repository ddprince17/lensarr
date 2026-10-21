import type { SyncImportCounts } from './sync-import-counts';
import type { SyncedTitle } from './synced-title';
import type { SyncedPerson } from './synced-person';

export interface SyncRun {
  id: string;
  batchId: string;
  connectionId: string;
  connectionName: string;
  kind: string;
  trigger: string;
  historyScope: 'all-retained' | 'incremental' | null;
  historySince: string | null;
  requestedBy: string;
  queuedAt: string;
  startedAt: string | null;
  finishedAt: string | null;
  status: 'queued' | 'running' | 'succeeded' | 'failed' | 'interrupted' | 'cancelled';
  stage: 'queued' | 'reading' | 'preparing' | 'artwork' | 'saving' | 'completed';
  counts: SyncImportCounts;
  titles: SyncedTitle[];
  people: SyncedPerson[];
  warnings: string[];
  errorCode: string | null;
  error: string | null;
  technicalDetails?: string | null;
  remediation: string[];
}
