import type { MediaFile } from './media-file';
import type { WatchTime } from './watch-time';

export interface Media {
  key: string;
  scopeKind?: 'wholeTitle' | 'season' | 'episode';
  parentTitleKey?: string | null;
  seasonNumber?: number | null;
  episodeNumber?: number | null;
  episodeCount?: number;
  title: string;
  posterUrl: string | null;
  kind: 'movie' | 'series';
  year: number | null;
  genres: string[];
  tags: string[];
  collections: string[];
  ratings: string[];
  libraryIds: string[];
  firstAvailableAt: string | null;
  firstObservedAt: string;
  latestAddedAt: string;
  estimatedBytes: number | null;
  plays: number;
  recordedPlays: number;
  nativeHistoryPlays: number;
  providerPlayCount: number | null;
  watchHours: number | null;
  watchTime: WatchTime;
  uniqueViewers: number;
  completions: number;
  lastPlayedAt: string | null;
  protectedItem: boolean;
  protectionReasons: string[];
  historyReliable: boolean;
  sharedAssetsVerified: boolean;
  viewerIds: string[];
  sources: {
    id: string;
    connectionId: string;
    externalId: string;
    libraryName: string;
    providerIds: Record<string, string>;
    sourceAddedAt: string | null;
    files: MediaFile[];
  }[];
}
