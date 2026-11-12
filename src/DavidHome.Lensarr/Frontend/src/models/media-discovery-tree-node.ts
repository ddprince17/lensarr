import type { MediaPathContext } from './media-path-context';
import type { MediaDiscoveryHit } from './media-discovery-hit';
export interface MediaDiscoveryTreeNode {
  context: MediaPathContext;
  exemplar: MediaDiscoveryHit;
  hit?: MediaDiscoveryHit;
  children: MediaDiscoveryTreeNode[];
}
