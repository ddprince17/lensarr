import type { MediaArtwork } from '../models/media-artwork';

/** Uses only bounded same-origin proxy references; provenance, not URL inequality, establishes own art. */
export function mediaArtworkSources(
  artwork: MediaArtwork | undefined,
  ownScope?: string,
): string[] {
  if (!artwork || (ownScope && !artwork.hasDistinctOwn)) return [];
  const identities = new Set<string>();
  return artwork.candidates
    .filter((candidate) => {
      if (ownScope && (candidate.isInherited || candidate.originScopeKey !== ownScope))
        return false;
      if (!candidate.url.startsWith('/api/') || candidate.url.startsWith('//')) return false;
      const identity = candidate.assetIdentity || candidate.key;
      if (identities.has(identity)) return false;
      identities.add(identity);
      return true;
    })
    .slice(0, 6)
    .map((candidate) => candidate.url);
}
