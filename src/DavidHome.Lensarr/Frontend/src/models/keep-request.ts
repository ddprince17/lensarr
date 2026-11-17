export interface KeepRequest {
  id: string;
  batchId: string;
  itemKey: string;
  personName?: string | null;
  personId: string;
  reason: string;
  status: string;
  createdAt: string;
  itemTitle: string;
  scopeLabel: string;
  decisionVersion: number;
  planRevision: number;
  canDecide: boolean;
  canChangeDecision: boolean;
  decisionBlocker?: string | null;
  decisionMessage?: string | null;
  protectionReviewUrl?: string | null;
  decidedAt?: string | null;
  decidedBy?: string | null;
  decisionReason?: string | null;
}
