import type { KeepRequest } from './keep-request';

export interface KeepDecisionEdit {
  request: KeepRequest;
  returnFocus: HTMLElement;
  onSave: (request: KeepRequest, decision: string, reason: string) => Promise<void>;
}
