import type { CleanupPlanOwner } from '../models/cleanup-plan-owner';
import type { CursorPage } from '../models/cursor-page';
import { api } from './api-client';

/** Reads one explicit, bounded owner page for the currently visible policy scope. */
export function readCleanupPlanOwners(
  itemKey: string,
  libraryIds: string[],
  cursor: string | null,
  signal: AbortSignal,
): Promise<CursorPage<CleanupPlanOwner>> {
  const query = new URLSearchParams({ itemKey, pageSize: '25' });
  if (cursor) {
    query.set('cursor', cursor);
  }
  for (const libraryId of libraryIds) {
    query.append('libraryIds', libraryId);
  }
  return api<CursorPage<CleanupPlanOwner>>(
    `/cleanup/ownership/plans?${query}`,
    'GET',
    undefined,
    signal,
  );
}
