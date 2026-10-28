export interface Target {
  itemKey: string;
  title: string;
  estimatedBytes: number | null;
  reason: string;
  status: string;
  result: string | null;
}
