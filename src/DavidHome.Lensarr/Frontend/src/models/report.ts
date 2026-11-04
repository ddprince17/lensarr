import type { ReportItem } from './report-item';
export interface Report {
  batchId: string;
  batchName: string;
  batchRevision: number;
  personId: string;
  name: string;
  email: string | null;
  deleteAfter: string | null;
  noticeDays: number;
  requested: ReportItem[];
  other: ReportItem[];
  warnings: string[];
}
