import type { Rule } from './rule';
export interface Protection {
  id: string;
  name: string;
  itemKey: string | null;
  itemKeys: string[];
  rule: Rule | null;
  expiresAt: string | null;
  prompt: string | null;
  createdBy: string;
}

export const protectionItemKeys = (protection: Protection): string[] => [
  ...new Set([...(protection.itemKeys ?? []), ...(protection.itemKey ? [protection.itemKey] : [])]),
];
