import type { MediaScopeKind } from './media-scope-kind';
export interface MediaPathContext {
  key: string;
  rootKey: string;
  kind: MediaScopeKind;
  title: string;
  seasonNumber: number | null;
  episodeNumber: number | null;
}
