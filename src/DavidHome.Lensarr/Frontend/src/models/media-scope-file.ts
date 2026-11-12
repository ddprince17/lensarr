import type { MediaFile } from './media-file';
export interface MediaScopeFile {
  sourceItemId: string;
  connectionId: string;
  libraryId: string;
  seasonNumber: number | null;
  episodeNumber: number | null;
  assetIdentity: string;
  file: MediaFile;
}
