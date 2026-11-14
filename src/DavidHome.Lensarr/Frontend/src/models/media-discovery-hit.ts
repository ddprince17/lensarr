import type { Media } from './media';
import type { MediaPathContext } from './media-path-context';
import type { MediaArtwork } from './media-artwork';
import type { CleanupPolicyEligibility } from './cleanup-policy-eligibility';
import type { MediaScopeKind } from './media-scope-kind';
import type { TvNode } from './tv-node';
export interface MediaDiscoveryHit {
  key: string;
  kind: MediaScopeKind;
  rootKey: string;
  seasonNumber: number | null;
  episodeNumber: number | null;
  title: string;
  displayTitle: string;
  root: Media;
  item: Media;
  path: MediaPathContext[];
  artwork: MediaArtwork;
  eligibility: CleanupPolicyEligibility;
  canReview: boolean;
  preparedSelection?: TvNode & { revision: string };
  preparedPolicyKey?: string;
  canReviewReason: string | null;
  episodeCount: number;
  sourceCount: number;
}
