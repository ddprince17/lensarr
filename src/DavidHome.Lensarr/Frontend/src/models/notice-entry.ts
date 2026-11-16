import type { RequestRelationship } from './request-relationship';

export interface NoticeEntry {
  title: string;
  reason: string;
  requested: boolean;
  relationship: RequestRelationship;
  requestContext: string | null;
  episodeLabels: string[];
}
