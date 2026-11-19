import type { Report } from './report';

export interface NoticeRecipientStatus {
  batchId: string;
  personId: string;
  name: string;
  disposition:
    'eligible' | 'heldReview' | 'heldBlocked' | 'excludable' | 'existing' | 'notNotified' | null;
  reason: string;
  action: string;
  missingEmail: boolean;
  systemIdentity: boolean;
  requiresReview: boolean;
  reviewAcknowledged: boolean;
  hasDeliveryHistory: boolean;
  deliveryStatus: string | null;
  canApprove: boolean;
  canExclude: boolean;
  report: Report | null;
  artwork: NonNullable<Report['artwork']>;
}
