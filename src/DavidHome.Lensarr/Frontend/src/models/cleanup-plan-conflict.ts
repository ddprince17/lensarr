/** Current administrator-visible active-plan ownership for one exact cleanup scope. */
export interface CleanupPlanConflict {
  itemKey: string;
  owningPlanId: string | null;
  owningPlanName: string | null;
  ownerCount: number;
  indexReady: boolean;
}
