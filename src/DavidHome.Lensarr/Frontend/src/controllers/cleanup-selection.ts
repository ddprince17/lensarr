import type { TvNode } from '../models/tv-node';

export interface CleanupSelection {
  selected: Set<string>;
  proofs: Map<string, TvNode>;
}

/** Apply a whole page before publishing any state to the view. */
export function changeCleanupSelection(
  current: CleanupSelection,
  nodes: TvNode[],
  selected: boolean,
  limit: number,
): CleanupSelection | null {
  const next = { selected: new Set(current.selected), proofs: new Map(current.proofs) };
  for (const node of nodes) {
    if (selected && (!node.complete || !node.eligible || !node.fingerprint)) return null;
    const removed = new Set(node.episodeKeys);
    for (const key of [...next.selected]) {
      const parent = next.proofs.get(key);
      if (!parent || key === node.key) continue;
      const overlap = parent.episodeKeys.some((episode) => removed.has(episode));
      if (!overlap) continue;
      if (selected && node.episodeKeys.every((episode) => parent.episodeKeys.includes(episode)))
        continue;
      if (parent.episodeCount !== parent.episodeKeys.length) return null;
      next.selected.delete(key);
      for (const episode of parent.episodeKeys) {
        if (removed.has(episode)) continue;
        const fingerprint = parent.episodeFingerprints[episode];
        // A parent proof never grants authority to an unverified child scope.
        if (!fingerprint) return null;
        const coordinates = episode.split('~tv~')[1]?.split(':');
        if (!coordinates || coordinates.length !== 2) return null;
        next.selected.add(episode);
        next.proofs.set(episode, {
          ...parent,
          key: episode,
          seasonNumber: Number(coordinates[0]),
          episodeNumber: Number(coordinates[1]),
          episodeCount: 1,
          episodeKeys: [episode],
          fingerprint,
          assetKeys: parent.episodeAssets[episode] || [],
          item: {
            ...parent.item,
            key: episode,
            parentTitleKey: episode.split('~tv~')[0],
            scopeKind: 'episode',
            seasonNumber: Number(coordinates[0]),
            episodeNumber: Number(coordinates[1]),
          },
        });
      }
    }
    if (selected) {
      const covered = [...next.selected].some((key) => {
        const parent = next.proofs.get(key);
        return (
          key !== node.key &&
          node.episodeKeys.length > 0 &&
          node.episodeKeys.every((episode) => parent?.episodeKeys.includes(episode))
        );
      });
      if (!covered) {
        next.selected.add(node.key);
        next.proofs.set(node.key, node);
      }
    } else {
      next.selected.delete(node.key);
    }
  }
  const episodes = new Set<string>();
  for (const key of next.selected) {
    for (const episode of next.proofs.get(key)?.episodeKeys ?? []) episodes.add(episode);
  }
  if (next.selected.size > limit || episodes.size > limit) return null;
  for (const key of next.proofs.keys()) {
    if (!next.selected.has(key)) next.proofs.delete(key);
  }
  return next;
}
