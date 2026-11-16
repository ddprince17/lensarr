import './public-notice.css';

import type { NoticeItemFilter } from './models/notice-item-filter';
import type { RequestRelationship } from './models/request-relationship';
import type { NoticePage } from './models/notice-page';

function element<T extends HTMLElement>(selector: string): T {
  const result = document.querySelector<T>(selector);
  if (!result) throw new Error('The private notice page is incomplete.');
  return result;
}
const list = element<HTMLTableSectionElement>('#notice-items');
const table = element<HTMLTableElement>('#notice-table');
const filter = element<HTMLSelectElement>('#notice-filter');
const status = element<HTMLParagraphElement>('#notice-status');
const count = element<HTMLParagraphElement>('#notice-count');
const plan = element<HTMLParagraphElement>('#notice-plan');
const expiry = element<HTMLParagraphElement>('#notice-expiry');
const form = element<HTMLFormElement>('#notice-search-form');
const search = element<HTMLInputElement>('#notice-search');
const pagination = element<HTMLElement>('#notice-pagination');
const previous = element<HTMLButtonElement>('#notice-previous');
const next = element<HTMLButtonElement>('#notice-next');
const retry = element<HTMLButtonElement>('#notice-retry');
const storageKey = 'lensarr.private-notice:' + location.pathname;
const fragment = location.hash.slice(1);
const filterHint = new URLSearchParams(location.search).get('filter');
const filterStorageKey = storageKey + '.filter';
const isFilter = (value: string): value is NoticeItemFilter =>
  value === 'all' || value === 'related' || value === 'other';
let submittedFilter: NoticeItemFilter = filterHint && isFilter(filterHint) ? filterHint : 'all';
history.replaceState(null, '', location.pathname);
let token = fragment;
try {
  if (token) sessionStorage.setItem(storageKey, token);
  else {
    token = sessionStorage.getItem(storageKey) ?? '';
    const restored = sessionStorage.getItem(filterStorageKey);
    if (filterHint === null && restored && isFilter(restored)) submittedFilter = restored;
  }
} catch {
  console.warn(
    'Private notice tab storage is unavailable; keep the email link to reopen this page.',
  );
}
filter.value = submittedFilter;
const relationshipLabels: Record<RequestRelationship, string> = {
  unknown: 'Unknown',
  directMovie: 'Direct movie request',
  relatedSeries: 'Related series request · season scope unrecorded',
  relatedSeason: 'Related season request · not episode-specific',
  noMatchingRequest: 'No matching request',
};
let submittedSearch = '';
let currentCursor: string | null = null;
let nextCursor: string | null = null;
let previousCursors: (string | null)[] = [];
let pageRequest: AbortController | undefined;
let watchRequest: AbortController | undefined;
let deadlineTimer: ReturnType<typeof setTimeout> | undefined;
let generation = 0;
let invalid = false;

function clearContent(): void {
  list.replaceChildren();
  table.hidden = true;
  plan.textContent = '';
  count.textContent = '';
  expiry.textContent = '';
  pagination.hidden = true;
  previous.disabled = true;
  next.disabled = true;
}
function unavailable(): void {
  generation++;
  pageRequest?.abort();
  clearContent();
  status.textContent = 'This notice is temporarily unavailable. Try again to check access.';
  retry.hidden = false;
}
function revoke(): void {
  invalid = true;
  generation++;
  pageRequest?.abort();
  watchRequest?.abort();
  clearTimeout(deadlineTimer);
  clearContent();
  form.hidden = true;
  search.value = '';
  submittedSearch = '';
  retry.hidden = true;
  status.textContent = 'This private notice link is invalid or has expired.';
  token = '';
  try {
    sessionStorage.removeItem(storageKey);
    sessionStorage.removeItem(filterStorageKey);
  } catch {
    console.warn('Private notice tab storage could not be cleared.');
  }
}
function render(page: NoticePage, elapsed: number): void {
  const remaining = page.expiresAt
    ? Date.parse(page.expiresAt) - Date.parse(page.serverTime) - elapsed
    : null;
  if (remaining !== null && remaining <= 0) {
    revoke();
    return;
  }
  plan.textContent = page.planName;
  count.textContent = `${page.total} planned items in your notice. ${page.filterTotal} in this filter before search.`;
  status.textContent = page.items.length
    ? `Showing ${page.start}–${page.start + page.items.length - 1} of ${page.matches} matching planned items.`
    : 'No planned items match this filter and search.';
  for (const item of page.items) {
    const row = document.createElement('tr');
    const details = document.createElement('td');
    const relationship = document.createElement('td');
    relationship.className = 'notice-relationship';
    relationship.dataset.relationship = item.relationship;
    relationship.textContent = relationshipLabels[item.relationship] ?? 'Unknown';
    row.dataset.noticeItem = '';
    const section = document.createElement('span');
    section.className = 'notice-section';
    section.textContent = item.requested ? 'Related to your requests' : 'Other planned item';
    const title = document.createElement('h2');
    title.textContent = item.title;
    const reason = document.createElement('p');
    reason.className = 'notice-reason';
    reason.textContent = item.reason;
    details.append(section, title, reason);
    if (item.requestContext) {
      const context = document.createElement('p');
      context.className = 'notice-context';
      context.textContent = item.requestContext;
      details.append(context);
    }
    if (item.episodeLabels.length) {
      const episodes = document.createElement('ul');
      episodes.className = 'notice-episodes';
      for (const label of item.episodeLabels) {
        const episode = document.createElement('li');
        episode.textContent = label;
        episodes.append(episode);
      }
      details.append(episodes);
    }
    row.append(details, relationship);
    list.append(row);
  }
  table.hidden = false;
  form.hidden = false;
  pagination.hidden = false;
  previous.disabled = previousCursors.length === 0;
  nextCursor = page.nextCursor;
  next.disabled = nextCursor === null;
  clearTimeout(deadlineTimer);
  if (page.expiresAt) {
    expiry.textContent = `Available until ${new Date(page.expiresAt).toLocaleString()}.`;
    deadlineTimer = setTimeout(
      remaining! <= 2_147_483_647 ? revoke : () => void loadPage(currentCursor),
      Math.min(remaining!, 2_147_483_647),
    );
  } else {
    expiry.textContent = 'The waiting period begins after all required notices are complete.';
  }
}
async function loadPage(cursor: string | null): Promise<void> {
  if (invalid || document.hidden) return;
  const focus = document.activeElement instanceof HTMLElement ? document.activeElement : null;
  const version = ++generation;
  pageRequest?.abort();
  pageRequest = new AbortController();
  clearContent();
  status.textContent = 'Checking your planned items…';
  retry.hidden = true;
  currentCursor = cursor;
  const started = performance.now();
  const url = new URL('items', location.href);
  url.searchParams.set('filter', submittedFilter);
  if (submittedSearch) url.searchParams.set('search', submittedSearch);
  if (cursor) url.searchParams.set('cursor', cursor);
  try {
    const response = await fetch(url, {
      headers: { Authorization: `Bearer ${token}` },
      credentials: 'omit',
      cache: 'no-store',
      redirect: 'error',
      signal: pageRequest.signal,
    });
    if (version !== generation) return;
    if (response.status === 404) {
      revoke();
      return;
    }
    if (!response.ok) {
      unavailable();
      return;
    }
    const page = (await response.json()) as NoticePage;
    if (version !== generation || invalid || document.hidden) return;
    render(page, performance.now() - started);
    if (!invalid && focus && document.activeElement === document.body)
      focus.focus({ preventScroll: true });
    if (!invalid) void watch();
  } catch {
    if (version === generation && !invalid) unavailable();
  }
}
async function watch(): Promise<void> {
  if (invalid || (watchRequest && !watchRequest.signal.aborted)) return;
  const controller = new AbortController();
  watchRequest = controller;
  try {
    const response = await fetch(new URL('watch', location.href), {
      headers: { Authorization: `Bearer ${token}` },
      credentials: 'omit',
      cache: 'no-store',
      redirect: 'error',
      signal: controller.signal,
    });
    if (response.status === 404) {
      revoke();
      return;
    }
    if (!response.ok || !response.body) {
      unavailable();
      return;
    }
    const reader = response.body.getReader();
    const decoder = new TextDecoder();
    let buffer = '';
    while (!invalid) {
      const result = await reader.read();
      if (result.done) break;
      buffer += decoder.decode(result.value, { stream: true });
      let boundary: number;
      while ((boundary = buffer.indexOf('\n\n')) >= 0) {
        const event = buffer.slice(0, boundary);
        buffer = buffer.slice(boundary + 2);
        if (event.includes('event: revoked')) {
          revoke();
          return;
        }
        if (event.includes('event: refresh')) void loadPage(currentCursor);
      }
    }
    if (!invalid && !controller.signal.aborted) unavailable();
  } catch {
    if (!invalid && !controller.signal.aborted) unavailable();
  } finally {
    if (watchRequest === controller) watchRequest = undefined;
  }
}
filter.addEventListener('change', () => {
  if (!isFilter(filter.value)) return;
  submittedFilter = filter.value;
  try {
    sessionStorage.setItem(filterStorageKey, submittedFilter);
  } catch {
    console.warn('Private notice filter storage is unavailable.');
  }
  previousCursors = [];
  void loadPage(null);
});
form.addEventListener('submit', (event) => {
  event.preventDefault();
  submittedSearch = search.value.trim();
  previousCursors = [];
  void loadPage(null);
});
next.addEventListener('click', () => {
  if (!nextCursor) return;
  previousCursors.push(currentCursor);
  void loadPage(nextCursor);
});
previous.addEventListener('click', () => void loadPage(previousCursors.pop() ?? null));
retry.addEventListener('click', () => void loadPage(currentCursor).then(watch));
document.addEventListener('visibilitychange', () => {
  if (document.hidden) {
    generation++;
    pageRequest?.abort();
    clearContent();
  } else if (!invalid) void loadPage(currentCursor).then(watch);
});
window.addEventListener('pageshow', (event) => {
  if (event.persisted && !invalid) {
    clearContent();
    void loadPage(currentCursor).then(watch);
  }
});
window.addEventListener('pagehide', () => {
  pageRequest?.abort();
  watchRequest?.abort();
  clearContent();
});
if (!/^[A-Za-z0-9_-]{43}$/.test(token)) revoke();
else if (filterHint !== null && !isFilter(filterHint)) {
  form.hidden = false;
  status.textContent = 'That planned-item filter is invalid. Choose a filter, then Search.';
} else void loadPage(null).then(watch);
