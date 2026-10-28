import type { ExternalAccount } from './external-account';
import type { WatchTime } from './watch-time';
export interface Person {
  id: string;
  name: string;
  avatarUrl: string | null;
  email: string | null;
  reportEnabled: boolean;
  libraryAccessConfirmed: boolean;
  allowedLibraryIds: string[];
  plays: number;
  recordedPlays: number;
  nativeHistoryPlays: number;
  providerPlayCount: number | null;
  favoriteBasis: string;
  watchHours: number | null;
  watchTime: WatchTime;
  uniqueTitles: number;
  favoriteMovie: string | null;
  favoriteSeries: string | null;
  lastPlayedAt: string | null;
  accounts: ExternalAccount[];
}
