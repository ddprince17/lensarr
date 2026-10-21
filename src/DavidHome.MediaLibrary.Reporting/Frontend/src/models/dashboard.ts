import type { Community } from './community';
import type { Media } from './media';
import type { Person } from './person';
import type { WatchTime } from './watch-time';
import type { PersonActivitySource } from './person-activity-source';
export interface Dashboard {
  movies: number;
  series: number;
  plays: number;
  recordedPlays: number;
  nativeHistoryPlays: number;
  watchHours: number | null;
  watchTime: WatchTime;
  sources: PersonActivitySource[];
  uniqueViewers: number;
  estimatedBytes: number;
  measuredSessions: number;
  sessions: number;
  topTitles: Media[];
  topPeople: Person[];
  personal: Person | null;
  timeline: {
    date: string;
    plays: number;
    native: number;
    hours: number;
    estimatedHours: number;
    estimatedPlays: number;
  }[];
  communities: Community[];
  unmatchedAccounts: number;
  minimumPlaySeconds: number;
  warnings: string[];
  cleanupSummary?: { eligibleTitles: number; estimatedBytes: number } | null;
}
