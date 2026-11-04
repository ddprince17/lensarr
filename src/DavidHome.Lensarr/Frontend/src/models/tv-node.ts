import type { Candidate } from './candidate';
export interface TvNode extends Candidate {
  key: string;
  seasonNumber: number | null;
  episodeNumber: number | null;
  episodeCount: number;
  complete: boolean;
  sourceItemIds: string[];
  episodeKeys: string[];
  assetKeys: string[];
  fingerprint: string;
  episodeFingerprints: Record<string, string>;
  episodeAssets: Record<string, string[]>;
  sourceLabels: Record<string, string>;
}
