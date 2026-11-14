import { api } from './api-client';
import type { CursorPage } from '../models/cursor-page';
import type { Person } from '../models/person';
import type { PersonWatchActivity } from '../models/person-watch-activity';
import type { TvPlaybackSource } from '../models/tv-playback-source';
import type { TvHistoryRecord } from '../models/tv-history-record';
import type { TvScopeContext } from '../models/tv-scope-context';

export function tvSources(
  root: string,
  scope: string,
  query: URLSearchParams,
  signal?: AbortSignal,
) {
  return api<CursorPage<TvPlaybackSource>>(
    `/tv/${encodeURIComponent(root)}/scopes/${encodeURIComponent(scope)}/sources?${query}`,
    'GET',
    undefined,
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

/** Aggregate viewing history for a scope. pageSize is fixed at 4. */
export function tvHistory(
  rootKey: string,
  scopeKey: string,
  query: URLSearchParams,
  signal?: AbortSignal,
) {
  return api<CursorPage<TvHistoryRecord>>(
    `/tv/${encodeURIComponent(rootKey)}/scopes/${encodeURIComponent(scopeKey)}/history?${query}`,
    'GET',
    undefined,
    signal,
  );
}

/** Bounded list of season options for master TV series. */
export function tvHistorySeasons(rootKey: string, query: URLSearchParams, signal?: AbortSignal) {
  return api<CursorPage<TvScopeContext>>(
    `/tv/${encodeURIComponent(rootKey)}/history/seasons?${query}`,
    'GET',
    undefined,
    signal,
  );
}

export type { TvHistoryRecord, TvScopeContext };
