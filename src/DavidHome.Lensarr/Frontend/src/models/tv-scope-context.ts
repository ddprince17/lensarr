/** A season context for the season dropdown. */
export interface TvScopeContext {
  key: string;
  rootKey: string;
  kind: string;
  title: string;
  seasonNumber: number | null;
  episodeNumber: number | null;
}
