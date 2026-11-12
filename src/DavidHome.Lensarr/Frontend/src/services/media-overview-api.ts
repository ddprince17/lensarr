import type { Watcher } from '../models/watcher';
import { api } from './api-client';
import type { MediaPathContext } from '../models/media-path-context';
import type { MediaOverview } from '../models/media-overview';
import type { MediaScopeFile } from '../models/media-scope-file';
import type { CursorPage } from '../models/cursor-page';

export function mediaScopeRoute(scope: MediaPathContext) {
  return `/tv/${encodeURIComponent(scope.rootKey)}/scopes/${encodeURIComponent(scope.key)}`;
}

export async function readMediaOverview(
  scope: MediaPathContext,
  days: string,
  signal: AbortSignal,
) {
  const query = new URLSearchParams();
  if (days) query.set('days', days);
  const overview = await api<MediaOverview>(
    `${mediaScopeRoute(scope)}/overview?${query}`,
    'GET',
    undefined,
    signal,
  );
  if (
    overview.scope.key !== scope.key ||
    overview.scope.rootKey !== scope.rootKey ||
    overview.scope.kind !== scope.kind ||
    overview.item.key !== scope.key
  )
    throw new Error('This overview no longer matches the selected item. Reload its details.');
  return overview;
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

export function readMediaViewers(
  scope: MediaPathContext,
  query: URLSearchParams,
  signal: AbortSignal,
) {
  return api<CursorPage<Watcher>>(
    `${mediaScopeRoute(scope)}/viewers?${query}`,
    'GET',
    undefined,
    signal,
  );
}
