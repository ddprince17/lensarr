import { api } from './api-client';
import type { Policy } from '../models/policy';
import type { TvBrowsePage } from '../models/tv-browse-page';
import type { TvBrowseRow } from '../models/tv-browse-row';
import type { TvNode } from '../models/tv-node';

export function browseTv(query: URLSearchParams, policy?: Policy, signal?: AbortSignal) {
  return api<TvBrowsePage>(
    `/tv/browse${policy ? '/preview' : ''}?${query}`,
    policy ? 'POST' : 'GET',
    policy,
    signal,
  );
}

/** Only a deliberate cleanup selection requests complete, frozen membership. */
export function certifyTvScope(
  row: TvBrowseRow,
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
