export interface NoticeDeliverySummary {
  batchId: string;
  revision: number;
  phase: string;
  deleteAfter: string | null;
  total: number;
  queued: number;
  sending: number;
  accepted: number;
  failed: number;
  deferred: number;
  paused: number;
  uncertain: number;
  excluded: number;
  smtpBusy: boolean;
  globalNextStartAt: string | null;
}
