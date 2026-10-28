import type { Media } from './media';
import type { Watcher } from './watcher';
export interface MediaState {
  detailMedia: Media | null;
  watchers: Watcher[];
  watchersLoading: boolean;
  watchersError: string;
}
