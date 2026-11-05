import { api } from './api-client';
import type { CursorPage } from '../models/cursor-page';
import type { Person } from '../models/person';
import type { PersonWatchActivity } from '../models/person-watch-activity';
import type { TvPlaybackSource } from '../models/tv-playback-source';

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
