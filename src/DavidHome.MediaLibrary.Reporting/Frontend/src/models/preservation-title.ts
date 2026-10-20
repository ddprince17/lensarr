export interface PreservationTitle {
  key: string;
  title: string;
  kind: 'movie' | 'series' | null;
  year: number | null;
  available: boolean;
}
