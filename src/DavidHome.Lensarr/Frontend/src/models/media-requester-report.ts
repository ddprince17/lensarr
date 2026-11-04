import type { CursorPage } from './cursor-page';
import type { MediaRequester } from './media-requester';
import type { MediaRequestSource } from './media-request-source';

export interface MediaRequesterReport {
  titleKey: string;
  kind: 'movie' | 'series';
  requests: CursorPage<MediaRequester>;
  sources: MediaRequestSource[];
  hasProviderIds: boolean;
}
