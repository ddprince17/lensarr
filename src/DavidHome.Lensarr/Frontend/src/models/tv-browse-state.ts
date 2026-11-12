import type { MediaDiscoveryView } from './media-discovery-view';
export interface TvBrowseState {
  view: MediaDiscoveryView;
  search: string;
  sort: string;
  revision: string;
  totalCount: number;
  changed: boolean;
}
