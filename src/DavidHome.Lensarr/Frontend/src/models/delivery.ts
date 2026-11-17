export interface Delivery {
  id: string;
  batchId: string;
  recipientName: string;
  recipient: string;
  batchRevision: number;
  smtpAttemptCount: number | null;
  automaticAttemptCount: number | null;
  automaticAttemptLimit: number;
  nextAttemptAt: string | null;
  canRetry: boolean;
  retryMessage: string | null;
  status: string;
  sentAt: string | null;
  error: string | null;
  exclusionReason?: 'none' | 'systemIdentity' | 'missingEmail';
  excludedAt?: string | null;
}
