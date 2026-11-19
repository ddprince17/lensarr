import type { ApiError } from '../models/api-error';
import { ApiRequestError } from '../models/api-request-error';
import { apiUrl } from '../utils/api-url';

let csrf = '';
export const setCsrf = (value: string): void => {
  csrf = value;
};
export async function api<T>(
  path: string,
  method = 'GET',
  body?: unknown,
  signal?: AbortSignal,
): Promise<T> {
  const response = await fetch(apiUrl(path), {
    method,
    credentials: 'same-origin',
    priority: 'high',
    signal: signal ?? null,
    headers: {
      'Content-Type': 'application/json',
      ...(method !== 'GET' ? { 'X-CSRF-TOKEN': csrf } : {}),
    },
    ...(body !== undefined ? { body: JSON.stringify(body) } : {}),
  });
  if (response.status === 401) window.dispatchEvent(new Event('session-expired'));
  if (!response.ok) {
    const error = (await response.json().catch(() => ({
      error:
        response.status === 429
          ? 'Too many attempts. Wait a minute before trying again.'
          : 'The request failed.',
    }))) as ApiError;
    if (
      response.status === 503 &&
      ['initializing', 'initialization_failed', 'initialization_cancelled'].includes(
        error.code || '',
      )
    )
      window.dispatchEvent(new Event('application-preparing'));
    throw new ApiRequestError(
      response.status,
      error.error || error.detail || error.title || `Request failed (${response.status}).`,
      error.noticePreparation,
      error.keepDecision,
      error.cleanupPlans,
    );
  }
  const text = await response.text();
  return (text ? JSON.parse(text) : undefined) as T;
}
