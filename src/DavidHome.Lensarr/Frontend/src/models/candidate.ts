import type { CleanupPolicyEligibility } from './cleanup-policy-eligibility';
import type { Media } from './media';
export interface Candidate {
  item: Media;
  eligible: boolean;
  eligibility?: CleanupPolicyEligibility;
  reasons: string[];
  warnings: string[];
}
