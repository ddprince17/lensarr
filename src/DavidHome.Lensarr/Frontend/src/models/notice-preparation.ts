import type { NoticeRecipientSummary } from './notice-recipient-summary';

export interface NoticePreparation {
  revision: number;
  summary: NoticeRecipientSummary;
  canQueue: boolean;
  blocker: string | null;
}
