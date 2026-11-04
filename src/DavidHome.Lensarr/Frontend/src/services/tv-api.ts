import { api } from './api-client';
import type { CursorPage } from '../models/cursor-page';
import type { TvNode } from '../models/tv-node';
import type { Policy } from '../models/policy';
import type { Person } from '../models/person';
import type { PersonWatchActivity } from '../models/person-watch-activity';

export function tvNodes(
  root: string,
  path: string,
  query: URLSearchParams,
  policy: Policy | undefined,
  signal?: AbortSignal,
) {
  return api<CursorPage<TvNode>>(
    `/tv/${encodeURIComponent(root)}${path}${policy ? '/preview' : ''}?${query}`,
    policy ? 'POST' : 'GET',
    policy,
    signal,
  );
}
export function tvPeople(admin: boolean, query: URLSearchParams, signal?: AbortSignal) {
  return api<CursorPage<Person>>(
    `/people${admin ? '/choices' : ''}?${query}`,
    'GET',
    undefined,
    signal,
  );
}
export async function tvActivity(route: string, query: URLSearchParams, signal?: AbortSignal) {
  const result = await api<
    CursorPage<PersonWatchActivity> & { activity?: CursorPage<PersonWatchActivity> }
  >(`${route}?${query}`, 'GET', undefined, signal);
  return result.activity ?? result;
}
