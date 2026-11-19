import { api } from './api-client';
import type { CursorPage } from '../models/cursor-page';
import type { Target } from '../models/target';

/** Reads only one requested page of the exact plan's frozen records. */
export function readCleanupPlanTargets(
  batchId: string,
  query: URLSearchParams,
  signal: AbortSignal,
) {
  return api<CursorPage<Target>>(
    `/cleanup/batches/${encodeURIComponent(batchId)}/targets?${query}`,
    'GET',
    undefined,
    signal,
  );
}
