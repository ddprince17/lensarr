import type { KeepBulkDecisionInput } from '../models/keep-bulk-decision-input';
import type { KeepBulkDecisionResult } from '../models/keep-bulk-decision-result';
import type { KeepDecision } from '../models/keep-decision';
import type { KeepRequest } from '../models/keep-request';
import { api } from './api-client';

export const maximumBulkKeepRequests = 100;

export function canSelectKeepRequest(request: KeepRequest): boolean {
  return request.status === 'pending' && request.canDecide;
}

export async function submitBulkKeepDecision(
  requests: KeepRequest[],
  decision: KeepDecision,
): Promise<KeepBulkDecisionResult> {
  if (
    requests.length < 1 ||
    requests.length > maximumBulkKeepRequests ||
    requests.some((request) => !canSelectKeepRequest(request))
  ) {
    throw new Error('Select 1 to 100 pending keep requests that are available for a decision.');
  }

  const input: KeepBulkDecisionInput = {
    decision,
    items: requests.map((request) => ({
      id: request.id,
      expectedVersion: request.decisionVersion,
      expectedPlanRevision: request.planRevision,
      expectedStatus: request.status,
    })),
  };
  return api<KeepBulkDecisionResult>('/keep-requests/decisions/bulk', 'POST', input);
}
