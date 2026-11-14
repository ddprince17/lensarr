import type { CleanupPolicyEligibility } from '../models/cleanup-policy-eligibility';
import type { MediaScopeKind } from '../models/media-scope-kind';
/** Policy decisions are independent of inventory proof, numbering and action-size limits. */
export function cleanupPolicyBlock(
  row: { key: string; rootKey: string; seasonNumber: number | null },
  decision: {
    key: string;
    rootKey: string;
    kind: MediaScopeKind;
    seasonNumber: number | null;
    eligibility: CleanupPolicyEligibility;
  },
): boolean {
  if (row.rootKey !== decision.rootKey) return false;
  if (row.key === decision.key && decision.eligibility.blockingReasons?.length) return true;
  const includes = (kind: string, key: string) =>
    kind === 'series' || kind === 'movie'
      ? true
      : kind === 'season'
        ? row.seasonNumber === decision.seasonNumber
        : row.key === key;
  if (decision.eligibility.policyEligible === false && includes(decision.kind, decision.key))
    return true;
  return (
    decision.eligibility.ancestorPolicyEligible === false &&
    decision.eligibility.ancestorReasons.some((issue) => includes(issue.kind, issue.scopeKey))
  );
}
