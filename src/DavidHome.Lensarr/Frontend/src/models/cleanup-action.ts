import type { MediaFile } from './media-file';
export interface CleanupAction {
  position: number;
  fileCount: number;
  affectedSourceCount: number;
  monitoringEpisodeCount: number;
  kind: 'delete' | 'unmonitor';
  connectionId: string;
  connectionName: string;
  provider: string;
  sourceItemId: string;
  affectedSourceItemIds?: string[];
  files?: MediaFile[];
  episodeMonitoring?: { episodeIds: number[] } | null;
  status: string;
  attemptedAt: string | null;
  result: string | null;
}
