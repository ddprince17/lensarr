export interface SyncProgress {
  phase: string;
  elapsedMilliseconds: number;
  phaseElapsedMilliseconds: number;
  lastProgressAt: string;
  lastProgressAgoMilliseconds: number;
  catalogRowsRead: number;
  counterRowsRead: number;
  pagesRead: number;
  mediaPrepared: number | null;
  countersPrepared: number | null;
  imagesProcessed: number;
  imagesTotal: number | null;
  recordsProcessed: number;
  recordsTotal: number | null;
}
