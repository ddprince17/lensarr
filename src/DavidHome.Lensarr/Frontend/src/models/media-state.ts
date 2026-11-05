import type { Media } from './media';
import type { Watcher } from './watcher';
import type { TvBrowseRow } from './tv-browse-row';
export interface MediaState {
  detailMedia: Media | null;
  detailScope: TvBrowseRow | null;
  watchers: Watcher[];
  watchersLoading: boolean;
  watchersError: string;
}
