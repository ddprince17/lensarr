import type { CleanupPolicyIssue } from './cleanup-policy-issue';
export interface CleanupPolicyEligibility {
  blockingReasons?: string[];
  policyEligible: boolean | null;
  ownReasons: CleanupPolicyIssue[];
  ancestorPolicyEligible: boolean | null;
  ancestorReasons: CleanupPolicyIssue[];
}
