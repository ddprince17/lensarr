import type { Policy } from './policy';
import type { Target } from './target';
export interface Batch {
  id: string;
  name: string;
  policy: Policy;
  targets: Target[];
  status: string;
  createdAt: string;
  approvedAt: string | null;
  deleteAfter: string | null;
  noticesCompletedAt: string | null;
  noticeDays: number;
  noticeRecipientIds: string[];
}
