import type { MediaDiscoveryHit } from '../models/media-discovery-hit';
import type { MediaDiscoveryTreeNode } from '../models/media-discovery-tree-node';
/** Only returned direct hits and at most two supplied ancestors. No discovery requests or inferred members. */
export function mediaDiscoveryTree(hits: MediaDiscoveryHit[]): MediaDiscoveryTreeNode[] {
  const roots: MediaDiscoveryTreeNode[] = [],
    nodes = new Map<string, MediaDiscoveryTreeNode>();
  for (const hit of hits) {
    let siblings = roots;
    for (const context of [
      ...hit.path.slice(0, 2),
      {
        key: hit.key,
        rootKey: hit.rootKey,
        kind: hit.kind,
        title: hit.title,
        seasonNumber: hit.seasonNumber,
        episodeNumber: hit.episodeNumber,
      },
    ]) {
      let node = nodes.get(context.key);
      if (!node) {
        node = { context, exemplar: hit, children: [] };
        nodes.set(context.key, node);
        siblings.push(node);
      }
      if (context.key === hit.key) node.hit = hit;
      siblings = node.children;
    }
  }
  return roots;
}
