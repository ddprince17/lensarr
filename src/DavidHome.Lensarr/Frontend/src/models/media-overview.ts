import type { Media } from './media';
import type { MediaPathContext } from './media-path-context';
import type { MediaArtwork } from './media-artwork';
import type { MediaCapabilities } from './media-capabilities';
export interface MediaOverview {
  scope: MediaPathContext;
  item: Media;
  parents: MediaPathContext[];
  artwork: MediaArtwork;
  capabilities: MediaCapabilities;
}
