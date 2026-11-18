export interface NoticeHeldReview {
  revision: number;
  fingerprint: string;
  reason: string;
  canApprove: boolean;
  canExclude: boolean;
  blocker: string | null;
  authorizedItems: number;
  totalItems: number;
  accessChangedAt: string | null;
}
