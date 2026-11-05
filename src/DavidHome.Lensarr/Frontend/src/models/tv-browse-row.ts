import type { Media } from './media';

/** Lightweight catalog facts, deliberately separate from cleanup selection certification. */
export interface TvBrowseRow {
  key: string;
  kind: 'season' | 'episode';
  rootKey: string;
  rootTitle: string;
  rootYear: number | null;
  rootItem: Media;
  seasonNumber: number | null;
  episodeNumber: number | null;
  episodeCount: number;
  sourceCount: number;
  numberingKnown: boolean;
  canReview: boolean;
  canReviewReason: 'numbering-unavailable' | 'selection-limit' | null;
  reviewRequired: true;
  eligible: null;
  item: Media;
}
