import type { WatchTime } from './watch-time';

export interface PersonWatchActivity {
  id: string;
  titleKey: string | null;
  sourceItemId: string | null;
  mediaServerConnectionId: string;
  title: string;
  seriesTitle: string | null;
  kind: string | null;
  seasonNumber: number | null;
  episodeNumber: number | null;
  progressPercent: number | null;
  startedAt: string;
  mediaServer: string;
  provider: string;
  evidence: string;
  qualified: boolean;
  watchTime: WatchTime;
}
