import { api } from './api-client';
import type { MediaPathContext } from '../models/media-path-context';
import type { MediaOverview } from '../models/media-overview';
import type { MediaScopeFile } from '../models/media-scope-file';
import type { CursorPage } from '../models/cursor-page';

export function mediaScopeRoute(scope: MediaPathContext) {
  return `/tv/${encodeURIComponent(scope.rootKey)}/scopes/${encodeURIComponent(scope.key)}`;
}

export function readMediaOverview(scope: MediaPathContext, days: string, signal: AbortSignal) {
  const query = new URLSearchParams();
  if (days) query.set('days', days);
  return api<MediaOverview>(
    `${mediaScopeRoute(scope)}/overview?${query}`,
    'GET',
    undefined,
    signal,
  );
}

export function readMediaFiles(
  scope: MediaPathContext,
  query: URLSearchParams,
  signal: AbortSignal,
) {
  return api<CursorPage<MediaScopeFile>>(
    `${mediaScopeRoute(scope)}/files?${query}`,
    'GET',
    undefined,
    signal,
  );
}
