import type { RequestRelationship } from './request-relationship';

export interface NoticeEntry {
  position: number | null;
  keepStatus: string | null;
  title: string;
  reason: string;
  requested: boolean;
  relationship: RequestRelationship;
  requestContext: string | null;
  episodeLabels: string[];
}
