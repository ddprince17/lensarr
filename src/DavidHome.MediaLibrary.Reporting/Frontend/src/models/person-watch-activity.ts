import type { WatchTime } from './watch-time';

export interface PersonWatchActivity {
  id: string;
  title: string;
  seriesTitle: string | null;
  kind: string | null;
  startedAt: string;
  mediaServer: string;
  provider: string;
  evidence: string;
  qualified: boolean;
  watchTime: WatchTime;
}
