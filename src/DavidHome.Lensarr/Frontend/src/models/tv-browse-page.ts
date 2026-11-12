import type { CursorPage } from './cursor-page';
import type { MediaDiscoveryHit } from './media-discovery-hit';

/** Totals describe matching metadata, never eligibility. */
export interface TvBrowsePage extends CursorPage<MediaDiscoveryHit> {
  totalCount: number;
  revision: string;
}
