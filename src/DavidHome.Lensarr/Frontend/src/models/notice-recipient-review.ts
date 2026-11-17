export interface NoticeRecipientReview {
  revision: number;
  capturedAt: string | null;
  noticeDays: number;
  fingerprint: string;
  canPrepare: boolean;
  blocker: string | null;
  recipients: {
    personId: string;
    name: string;
    reason: string;
    accessChangedAt: string | null;
    authorizedItems: number;
    totalItems: number;
  }[];
}
