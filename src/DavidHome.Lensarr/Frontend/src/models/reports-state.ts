import type { Batch } from './batch';
import type { Delivery } from './delivery';
import type { KeepItem } from './keep-item';
import type { KeepRequest } from './keep-request';
import type { Report } from './report';
export interface ReportsState {
  reports: Report[];
  batches: Batch[];
  selectedBatch: string;
  selectedBatchName: string;
  selectedReport: string;
  deliveries: Delivery[];
  keepRequests: KeepRequest[];
  keepItem: KeepItem | null;
  keepReason: string;
}
