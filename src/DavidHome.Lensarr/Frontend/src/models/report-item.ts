export interface ReportItem {
  itemKey: string;
  title: string;
  episodeLabels?: string[];
  reason: string;
  estimatedBytes: number | null;
  requestContext: string | null;
}
