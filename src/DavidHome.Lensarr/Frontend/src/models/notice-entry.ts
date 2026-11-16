export interface NoticeEntry {
  title: string;
  reason: string;
  requested: boolean;
  requestContext: string | null;
  episodeLabels: string[];
}
