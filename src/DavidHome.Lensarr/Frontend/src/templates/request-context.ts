/** Request scope describes retained Seerr evidence, never inferred episode or entire-series requests. */
export function requestContext(kind: 'movie' | 'series', seasons: number[]): string {
  if (kind === 'movie') return 'Movie request';
  if (!seasons.length) return 'Series request · Season scope unavailable';
  return `${seasons.length === 1 ? 'Season' : 'Seasons'} ${seasons.map((season) => (season === 0 ? '0 (specials)' : season)).join(', ')} requested`;
}
