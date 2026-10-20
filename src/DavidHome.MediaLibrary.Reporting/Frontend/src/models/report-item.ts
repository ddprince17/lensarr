export interface ReportItem {
  itemKey: string;
  title: string;
  reason: string;
  estimatedBytes: number | null;
  requestContext: string | null;
}
