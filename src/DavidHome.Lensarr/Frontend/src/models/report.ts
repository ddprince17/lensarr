import type { ReportItem } from './report-item';
export interface Report {
  batchId: string;
  personId: string;
  name: string;
  email: string | null;
  deleteAfter: string | null;
  noticeDays: number;
  requested: ReportItem[];
  other: ReportItem[];
  warnings: string[];
}
