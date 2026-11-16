export interface Delivery {
  id: string;
  batchId: string;
  recipient: string;
  status: string;
  sentAt: string | null;
  error: string | null;
  exclusionReason?: 'none' | 'systemIdentity' | 'missingEmail';
  excludedAt?: string | null;
}
