import type { WatchTime } from './watch-time';

export interface Watcher {
  id: string;
  name: string;
  plays: number;
  recordedPlays: number;
  nativeHistoryPlays: number;
  providerPlayCount: number | null;
  watchHours: number | null;
  watchTime: WatchTime;
  lastPlayedAt: string | null;
}
