import type { WatchTime } from './watch-time';

/** A single viewing history record with flattened metadata. */
export interface TvHistoryRecord {
  id: string;
  seriesKey: string | null;
  seriesTitle: string | null;
  sourceItemId: string | null;
  mediaServerConnectionId: string;
  title: string;
  personId: string | null;
  personName: string;
  connectionName: string;
  mediaServer: string;
  provider: string;
  evidence: string;
  startedAt: string;
  progressPercent: number | null;
  seasonNumber: number | null;
  episodeNumber: number | null;
  qualified: boolean;
  watchTime: WatchTime;
}
