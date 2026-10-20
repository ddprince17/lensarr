export interface Policy {
  inactiveDays: number;
  minimumAgeDays: number;
  includeNeverPlayed: boolean;
  neverPlayedAgeDays: number;
  maximumPlays: number | null;
  minimumSizeBytes: number | null;
  libraryIds: string[];
  kinds: string[];
}

export const defaultPolicy = (): Policy => ({
  inactiveDays: 365,
  minimumAgeDays: 90,
  includeNeverPlayed: false,
  neverPlayedAgeDays: 365,
  maximumPlays: null,
  minimumSizeBytes: null,
  libraryIds: [],
  kinds: ['movie', 'series'],
});
