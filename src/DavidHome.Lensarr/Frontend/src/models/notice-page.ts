import type { NoticeEntry } from './notice-entry';

export interface NoticePage {
  planName: string;
  total: number;
  matches: number;
  start: number;
  items: NoticeEntry[];
  nextCursor: string | null;
  expiresAt: string | null;
  serverTime: string;
}
