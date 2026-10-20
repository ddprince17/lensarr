export interface WatchTime {
  hours: number | null;
  knownHours: number | null;
  estimatedHours: number | null;
  estimatedPlays: number;
  counterEstimatedHours?: number | null;
  counterEstimatedPlays?: number;
  missingDurationPlays: number;
  source: string;
  plexAllTimeHours: number | null;
  plexAllTimeMovieHours: number | null;
  plexAllTimeSeriesHours: number | null;
  plexUpdatedAt: string | null;
}
