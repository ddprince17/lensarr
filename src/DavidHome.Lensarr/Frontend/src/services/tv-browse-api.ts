import { api } from './api-client';
import type { Policy } from '../models/policy';
import type { TvBrowsePage } from '../models/tv-browse-page';
import type { MediaDiscoveryHit } from '../models/media-discovery-hit';
import type { TvNode } from '../models/tv-node';

export function browseTv(query: URLSearchParams, policy?: Policy, signal?: AbortSignal) {
  return api<TvBrowsePage>(
    `/tv/discover${policy ? '/preview' : ''}?${query}`,
    policy ? 'POST' : 'GET',
    policy,
    signal,
  );
}

/** Only a deliberate cleanup selection requests complete, frozen membership. */
export function certifyTvScope(
  row: MediaDiscoveryHit,
  revision: string,
  policy: Policy,
  signal?: AbortSignal,
) {
  return api<TvNode & { revision: string }>(
    `/tv/${encodeURIComponent(row.rootKey)}/scopes/${encodeURIComponent(row.key)}/preview?${new URLSearchParams({ revision })}`,
    'POST',
    policy,
    signal,
  );
}
