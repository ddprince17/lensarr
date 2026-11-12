import type { Candidate } from '../models/candidate';
import type { TvNode } from '../models/tv-node';
import type { MediaDiscoveryHit } from '../models/media-discovery-hit';
import type { Policy } from '../models/policy';
import { api } from './api-client';
import { certifyTvScope } from './tv-browse-api';

/** Loaded only for explicit selection; browse summaries never supply operation proof. */
export async function reviewMediaSelection(
  row: MediaDiscoveryHit,
  revision: string,
  policy: Policy,
  signal: AbortSignal,
) {
  signal.throwIfAborted();
  let candidate: Candidate, node: TvNode | undefined;
  if (row.kind === 'movie' || row.kind === 'series') {
    const response = await api<{ items: Candidate[] }>(
      '/cleanup/selections/preview',
      'POST',
      { policy, itemKeys: [row.key] },
      signal,
    );
    const found = response.items.find((item) => item.item.key === row.key);
    if (!found) throw new Error('The selected title is no longer available. Reload the list.');
    candidate = found;
  } else {
    node = await certifyTvScope(row, revision, policy, signal);
    candidate = node;
  }
  signal.throwIfAborted();
  return {
    candidate,
    node,
    verified:
      candidate.eligible &&
      (!node || node.complete) &&
      candidate.eligibility?.policyEligible !== false &&
      candidate.eligibility?.ancestorPolicyEligible !== false,
  };
}
