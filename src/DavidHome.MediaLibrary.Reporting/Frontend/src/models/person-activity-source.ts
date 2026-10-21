import type { WatchTime } from './watch-time';

export interface PersonActivitySource {
  connectionId: string;
  name: string;
  provider: string;
  evidenceProviders: string[];
  recordedPlays: number;
  watchTime: WatchTime;
  lastSuccessfulSync: string | null;
  needsAttention: boolean;
}
