import type { MediaArtwork } from './media-artwork';
import type { MediaScopeKind } from './media-scope-kind';
export interface MediaPathContext {
  key: string;
  rootKey: string;
  kind: MediaScopeKind;
  title: string;
  artwork?: MediaArtwork;
  seasonNumber: number | null;
  episodeNumber: number | null;
}
