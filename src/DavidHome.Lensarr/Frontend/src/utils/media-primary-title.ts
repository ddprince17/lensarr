import type { MediaDiscoveryHit } from '../models/media-discovery-hit';
/** Flat names come from the server; grouped episode names retain their known coordinates. */
export function mediaPrimaryTitle(row: MediaDiscoveryHit, grouped: boolean): string {
  if (!grouped) return row.displayTitle;
  if (row.kind !== 'episode' || row.episodeNumber == null) return row.title;
  const coordinate = `${row.seasonNumber == null ? '' : `S${String(row.seasonNumber).padStart(2, '0')}`}E${String(row.episodeNumber).padStart(2, '0')}`;
  return row.title.startsWith(coordinate + ' ') ? row.title : `${coordinate} ${row.title}`;
}
