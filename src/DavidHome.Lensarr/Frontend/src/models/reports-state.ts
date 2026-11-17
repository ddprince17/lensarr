import type { NoticeRecipientReview } from './notice-recipient-review';
import type { Batch } from './batch';
import type { Delivery } from './delivery';
import type { KeepItem } from './keep-item';
import type { KeepRequest } from './keep-request';
import type { Report } from './report';
import type { NoticeQueueResult } from './notice-queue-result';
export interface ReportsState {
  recipientReview: NoticeRecipientReview | null;
  queueSummary: NoticeQueueResult | null;
  reports: Report[];
  smtpConfigured: boolean;
  batches: Batch[];
  selectedBatch: string;
  selectedBatchStatus: string;
  selectedBatchName: string;
  selectedBatchVerified: boolean;
  batchSelectionNotice: string;
  selectedReport: string;
  deliveries: Delivery[];
  keepRequests: KeepRequest[];
  keepDecisions: Record<string, { saving: boolean; error: string; feedback: string }>;
  keepItem: KeepItem | null;
  keepReason: string;
}
