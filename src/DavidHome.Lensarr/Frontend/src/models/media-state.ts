import type { Media } from './media';
import type { Watcher } from './watcher';
import type { MediaPathContext } from './media-path-context';
import type { MediaArtwork } from './media-artwork';
import type { MediaOverview } from './media-overview';
export interface MediaState {
  detailMedia: Pick<Media, 'title'> | null;
  detailScope: MediaPathContext | null;
  detailRoot: Pick<Media, 'key' | 'title' | 'kind'> | null;
  detailArtwork: MediaArtwork | null;
  detailDays: string;
  overview: MediaOverview | null;
  overviewLoading: boolean;
  overviewError: string;
  watchers: Watcher[];
  watchersLoading: boolean;
  watchersError: string;
}
