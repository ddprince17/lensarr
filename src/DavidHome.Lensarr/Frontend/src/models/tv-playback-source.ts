export interface TvPlaybackSource {
  sourceItemId: string;
  connectionId: string;
  connectionName: string;
  provider: string;
  libraryId: string;
  libraryName: string;
  title: string;
  seasonNumber: number | null;
  episodeNumber: number | null;
}
