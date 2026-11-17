export interface NoticeRetryItem {
  id: string;
  recipientName: string;
  recipient: string;
  canRetry: boolean;
  reason: string | null;
}
