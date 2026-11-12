import type { MediaArtworkCandidate } from './media-artwork-candidate';
export interface MediaArtwork {
  candidates: MediaArtworkCandidate[];
  hasDistinctOwn: boolean;
}
