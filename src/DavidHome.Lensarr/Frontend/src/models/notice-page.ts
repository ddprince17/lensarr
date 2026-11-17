import type { NoticeEntry } from './notice-entry';

export interface NoticePage {
  keepRequestsSupported: boolean;
  canRequestKeep: boolean;
  planName: string;
  total: number;
  filterTotal: number;
  matches: number;
  start: number;
  items: NoticeEntry[];
  nextCursor: string | null;
  expiresAt: string | null;
  serverTime: string;
}
