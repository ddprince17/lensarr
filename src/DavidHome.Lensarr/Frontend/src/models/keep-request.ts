export interface KeepRequest {
  id: string;
  batchId: string;
  itemKey: string;
  personName?: string | null;
  personId: string;
  reason: string;
  status: string;
  createdAt: string;
}
