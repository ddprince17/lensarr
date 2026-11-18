import './public-notice.css';

import type { NoticeItemFilter } from './models/notice-item-filter';
import type { RequestRelationship } from './models/request-relationship';
import type { NoticeEntry } from './models/notice-entry';
import type { NoticePage } from './models/notice-page';
import type { PublicKeepBulkResult } from './models/public-keep-bulk-result';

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
const pageSize = element<HTMLSelectElement>('#notice-page-size');
const pageNumber = element<HTMLElement>('#notice-page-number');
const pageCount = element<HTMLElement>('#notice-page-count');
const previous = element<HTMLButtonElement>('#notice-previous');
const next = element<HTMLButtonElement>('#notice-next');
const retry = element<HTMLButtonElement>('#notice-retry');
const keepDialog = element<HTMLDialogElement>('#notice-keep-dialog');
const keepForm = element<HTMLFormElement>('#notice-keep-form');
const keepTitle = element<HTMLParagraphElement>('#notice-keep-title');
const keepReason = element<HTMLTextAreaElement>('#notice-keep-reason');
const keepError = element<HTMLParagraphElement>('#notice-keep-error');
const keepCancel = element<HTMLButtonElement>('#notice-keep-cancel');
const keepSubmit = element<HTMLButtonElement>('#notice-keep-submit');
const keepHelp = element<HTMLParagraphElement>('#notice-keep-help');
const keepFeedback = element<HTMLParagraphElement>('#notice-keep-feedback');
const selection = element<HTMLElement>('#notice-selection');
const selectPage = element<HTMLInputElement>('#notice-select-page');
const selectedCount = element<HTMLElement>('#notice-selected-count');
const clearSelection = element<HTMLButtonElement>('#notice-clear-selection');
const reviewSelection = element<HTMLButtonElement>('#notice-review-selection');
const bulkDialog = element<HTMLDialogElement>('#notice-bulk-dialog');
const bulkForm = element<HTMLFormElement>('#notice-bulk-form');
const bulkTitles = element<HTMLElement>('#notice-bulk-titles');
const bulkReviewCount = element<HTMLElement>('#notice-bulk-review-count');
const bulkReason = element<HTMLTextAreaElement>('#notice-bulk-reason');
const bulkError = element<HTMLElement>('#notice-bulk-error');
const bulkCancel = element<HTMLButtonElement>('#notice-bulk-cancel');
const bulkSubmit = element<HTMLButtonElement>('#notice-bulk-submit');
const bulkResult = element<HTMLElement>('#notice-bulk-result');
const selected = new Map<number, string>();
let visibleEligible: NoticeEntry[] = [];
let bulkBusy = false;
let bulkRequest: AbortController | undefined;

let keepItem: NoticeEntry | null = null;
let keepTrigger: HTMLElement | null = null;
let keepRequest: AbortController | undefined;
let keepBusy = false;
let refreshAfterKeep = false;
const storageKey = 'lensarr.private-notice:' + location.pathname;
const fragmentParts = location.hash.slice(1).split('.');
const fragment = fragmentParts[0] ?? '';
let keepProof =
  fragmentParts.length === 2 && /^[A-Za-z0-9_-]{43}$/.test(fragmentParts[1] ?? '')
    ? fragmentParts[1]!
    : '';
const filterHint = new URLSearchParams(location.search).get('filter');
const filterStorageKey = storageKey + '.filter';
const isFilter = (value: string): value is NoticeItemFilter =>
  value === 'all' || value === 'related' || value === 'other';
let submittedFilter: NoticeItemFilter = filterHint && isFilter(filterHint) ? filterHint : 'all';
history.replaceState(null, '', location.pathname);
let token = fragment;
const proofStorageKey = (grant: string): string => storageKey + '.keep:' + grant;
function saveAuthority(): void {
  const previousToken = sessionStorage.getItem(storageKey);
  if (previousToken) sessionStorage.removeItem(proofStorageKey(previousToken));
  sessionStorage.setItem(storageKey, token);
  if (keepProof) sessionStorage.setItem(proofStorageKey(token), keepProof);
}
function clearProof(): void {
  keepProof = '';
  try {
    sessionStorage.removeItem(proofStorageKey(token));
  } catch {
    console.warn('Private notice request proof storage could not be cleared.');
  }
}
function restoreProof(): void {
  const saved = sessionStorage.getItem(proofStorageKey(token));
  keepProof = saved && /^[A-Za-z0-9_-]{43}$/.test(saved) ? saved : '';
  if (saved && !keepProof) sessionStorage.removeItem(proofStorageKey(token));
}
try {
  if (token) saveAuthority();
  else {
    token = sessionStorage.getItem(storageKey) ?? '';
    restoreProof();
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
let searchTimer: ReturnType<typeof setTimeout> | undefined;
let currentCursor: string | null = null;
let nextCursor: string | null = null;
let previousCursors: (string | null)[] = [];
let pageRequest: AbortController | undefined;
let watchRequest: AbortController | undefined;
let deadlineTimer: ReturnType<typeof setTimeout> | undefined;
let generation = 0;
let invalid = false;

function updateSelection(): void {
  selectedCount.textContent = `${selected.size} selected${selected.size === 100 ? ' (maximum 100)' : ''}`;
  reviewSelection.disabled = selected.size === 0 || bulkBusy;
  clearSelection.disabled = selected.size === 0 || bulkBusy;
  const checked = visibleEligible.filter(
    (item) => item.position !== null && selected.has(item.position),
  ).length;
  selectPage.checked = visibleEligible.length > 0 && checked === visibleEligible.length;
  selectPage.indeterminate = checked > 0 && checked < visibleEligible.length;
  selectPage.disabled = visibleEligible.length === 0 || bulkBusy;
  for (const checkbox of list.querySelectorAll<HTMLInputElement>('[data-select-position]')) {
    const position = Number(checkbox.dataset.selectPosition);
    checkbox.checked = selected.has(position);
    checkbox.disabled = bulkBusy || (!checkbox.checked && selected.size >= 100);
  }
}
function clearBulk(): void {
  bulkRequest?.abort();
  if (bulkDialog.open) bulkDialog.close();
  bulkBusy = false;
  bulkSubmit.disabled = false;
  bulkCancel.disabled = false;
  bulkReason.value = '';
  bulkError.textContent = '';
  selected.clear();
  visibleEligible = [];
  selection.hidden = true;
  bulkResult.replaceChildren();
}
function clearKeepForm(): void {
  keepRequest?.abort();
  if (keepDialog.open) keepDialog.close();
  keepItem = null;
  keepTitle.textContent = '';
  keepReason.value = '';
  keepError.textContent = '';
  keepBusy = false;
  keepSubmit.disabled = false;
  keepCancel.disabled = false;
}
function clearContent(preserveKeep = false): void {
  if (!preserveKeep) {
    clearKeepForm();
    clearBulk();
  }
  keepHelp.textContent = '';
  list.replaceChildren();
  visibleEligible = [];
  updateSelection();
  table.hidden = true;
  plan.textContent = '';
  count.textContent = '';
  expiry.textContent = '';
  if (!preserveKeep) pagination.hidden = true;
  previous.disabled = true;
  next.disabled = true;
}
function unavailable(): void {
  clearTimeout(searchTimer);
  keepFeedback.textContent = '';
  generation++;
  pageRequest?.abort();
  clearContent();
  status.textContent = 'This notice is temporarily unavailable. Try again to check access.';
  retry.hidden = false;
}
function revoke(): void {
  keepFeedback.textContent = '';
  clearBulk();
  invalid = true;
  clearTimeout(searchTimer);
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
  clearProof();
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
  if (!page.canRequestKeep && keepProof) clearProof();
  plan.textContent = page.planName;
  count.textContent = `${page.total} planned items in your notice. ${page.filterTotal} in this filter before search.`;
  status.textContent = page.items.length
    ? `Showing ${page.start}–${page.start + page.items.length - 1} of ${page.matches} matching planned items.`
    : 'No planned items match this filter and search.';
  keepHelp.textContent = page.canRequestKeep
    ? 'Choose an item and explain why you would like it kept. Requests wait for an administrator’s decision.'
    : page.keepRequestsSupported
      ? 'This tab can read your notice. To request an item be kept, reopen the original link in your notice email; this tab does not have its separate request proof.'
      : 'This older notice link is read-only. Linked application users can request an item be kept from Reports; this email link cannot submit a request.';
  visibleEligible = page.canRequestKeep
    ? page.items.filter((item) => item.position !== null && !item.keepStatus)
    : [];
  selection.hidden = !page.canRequestKeep;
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
    if (page.canRequestKeep && item.position !== null && !item.keepStatus) {
      const checkbox = document.createElement('input');
      checkbox.type = 'checkbox';
      checkbox.dataset.selectPosition = String(item.position);
      checkbox.setAttribute('aria-label', `Select ${item.title}`);
      checkbox.addEventListener('change', () => {
        if (checkbox.checked && selected.size < 100) selected.set(item.position!, item.title);
        else selected.delete(item.position!);
        updateSelection();
      });
      details.append(checkbox);
    }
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
    if (item.keepStatus) {
      const current = document.createElement('p');
      current.className = 'notice-keep-state';
      current.textContent =
        item.keepStatus === 'pending'
          ? 'Your keep request is pending administrator review.'
          : item.keepStatus === 'accepted'
            ? 'Your keep request was accepted.'
            : item.keepStatus === 'declined'
              ? 'Your keep request was declined.'
              : 'Your existing request needs administrator review.';
      details.append(current);
    } else if (page.canRequestKeep && item.position !== null) {
      const request = document.createElement('button');
      request.type = 'button';
      request.textContent = 'Request to keep';
      request.className = 'notice-keep-button';
      request.addEventListener('click', () => {
        keepItem = item;
        keepTrigger = request;
        keepTitle.textContent =
          item.title + (item.episodeLabels.length ? ' · ' + item.episodeLabels.join(', ') : '');
        keepReason.value = '';
        keepError.textContent = '';
        keepDialog.showModal();
        keepReason.focus();
      });
      details.append(request);
    }
    row.append(details, relationship);
    list.append(row);
  }
  updateSelection();
  table.hidden = false;
  form.hidden = false;
  pagination.hidden = false;
  pageNumber.textContent = `Page ${previousCursors.length + 1}`;
  pageCount.textContent = `${page.items.length} planned items on this page`;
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
  clearContent(true);
  status.textContent = 'Checking your planned items…';
  retry.hidden = true;
  currentCursor = cursor;
  const started = performance.now();
  const url = new URL('items', location.href);
  url.searchParams.set('filter', submittedFilter);
  url.searchParams.set('pageSize', pageSize.value);
  if (submittedSearch) url.searchParams.set('search', submittedSearch);
  if (cursor) url.searchParams.set('cursor', cursor);
  try {
    const response = await fetch(url, {
      headers: {
        Authorization: `Bearer ${token}`,
        ...(keepProof ? { 'X-Notice-Keep-Proof': keepProof } : {}),
      },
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
      headers: {
        Authorization: `Bearer ${token}`,
      },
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
        if (event.includes('event: refresh')) {
          if (keepBusy || bulkBusy) refreshAfterKeep = true;
          else void loadPage(currentCursor);
        }
      }
    }
    if (!invalid && !controller.signal.aborted) unavailable();
  } catch {
    if (!invalid && !controller.signal.aborted) unavailable();
  } finally {
    if (watchRequest === controller) watchRequest = undefined;
  }
}
keepDialog.addEventListener('keydown', (event) => {
  if (event.key !== 'Tab') return;
  const controls = [
    ...keepDialog.querySelectorAll<HTMLElement>('textarea:not(:disabled), button:not(:disabled)'),
  ];
  const first = controls[0];
  const last = controls.at(-1);
  if (event.shiftKey && document.activeElement === first) {
    event.preventDefault();
    last?.focus();
  } else if (!event.shiftKey && document.activeElement === last) {
    event.preventDefault();
    first?.focus();
  }
});
keepCancel.addEventListener('click', () => {
  if (keepBusy) return;
  clearKeepForm();
  keepTrigger?.focus();
});
keepDialog.addEventListener('cancel', (event) => {
  if (keepBusy) {
    event.preventDefault();
    return;
  }
  clearKeepForm();
  keepTrigger?.focus();
});
keepForm.addEventListener('submit', (event) => {
  event.preventDefault();
  if (keepBusy || invalid || !keepProof || keepItem?.position === null || !keepItem) return;
  const position = keepItem.position;
  const version = generation;
  keepBusy = true;
  keepSubmit.disabled = true;
  keepCancel.disabled = true;
  keepError.textContent = '';
  keepRequest = new AbortController();
  void (async () => {
    try {
      const response = await fetch(new URL('keep-requests', location.href), {
        method: 'POST',
        headers: {
          Authorization: `Bearer ${token}`,
          'X-Notice-Keep-Proof': keepProof,
          'Content-Type': 'application/json',
        },
        credentials: 'omit',
        cache: 'no-store',
        redirect: 'error',
        signal: keepRequest!.signal,
        body: JSON.stringify({ position, reason: keepReason.value }),
      });
      if (version !== generation || invalid || document.hidden) return;
      if (response.status === 404) {
        keepError.textContent = 'This item could not be requested. Checking your notice access.';
        refreshAfterKeep = true;
        return;
      }
      if (!response.ok) {
        const error = (await response
          .json()
          .catch(() => ({ error: 'The request could not be submitted. Try again.' }))) as {
          error?: string;
        };
        keepError.textContent = error.error ?? 'The request could not be submitted. Try again.';
        keepError.tabIndex = -1;
        keepError.focus();
        return;
      }
      const result = (await response.json()) as { status: string; alreadySubmitted: boolean };
      keepFeedback.textContent =
        result.status === 'pending'
          ? 'Your keep request is pending administrator review. The notice deadline was not changed.'
          : `Your existing keep request is ${result.status}. It was not reset.`;
      clearKeepForm();
      refreshAfterKeep = false;
      await loadPage(currentCursor);
      keepFeedback.focus();
    } catch (error) {
      if (
        !(error instanceof DOMException && error.name === 'AbortError') &&
        version === generation &&
        !invalid
      ) {
        keepError.textContent =
          'The request could not be confirmed. Try again; repeating a submission cannot create another request.';
      }
    } finally {
      keepBusy = false;
      keepSubmit.disabled = false;
      keepCancel.disabled = false;
      if (refreshAfterKeep && !invalid) {
        refreshAfterKeep = false;
        void loadPage(currentCursor);
      }
    }
  })();
});
selectPage.addEventListener('change', () => {
  for (const item of visibleEligible) {
    if (item.position === null) continue;
    if (selectPage.checked && selected.size < 100) selected.set(item.position, item.title);
    else if (!selectPage.checked) selected.delete(item.position);
  }
  updateSelection();
});
clearSelection.addEventListener('click', () => {
  selected.clear();
  updateSelection();
});
reviewSelection.addEventListener('click', () => {
  if (!selected.size || bulkBusy) return;
  bulkTitles.replaceChildren();
  bulkReviewCount.textContent = `Review ${selected.size} selected items before sending your request.`;
  for (const title of selected.values()) {
    const item = document.createElement('li');
    item.textContent = title;
    bulkTitles.append(item);
  }
  bulkError.textContent = '';
  bulkDialog.showModal();
  bulkReason.focus();
});
bulkCancel.addEventListener('click', () => {
  if (bulkBusy) return;
  bulkDialog.close();
  reviewSelection.focus();
});
bulkDialog.addEventListener('cancel', (event) => {
  if (bulkBusy) event.preventDefault();
  else reviewSelection.focus();
});
bulkDialog.addEventListener('keydown', (event) => {
  if (event.key !== 'Tab') return;
  const controls = [
    ...bulkDialog.querySelectorAll<HTMLElement>('textarea:not(:disabled), button:not(:disabled)'),
  ];
  const first = controls[0];
  const last = controls.at(-1);
  if (event.shiftKey && document.activeElement === first) {
    event.preventDefault();
    last?.focus();
  } else if (!event.shiftKey && document.activeElement === last) {
    event.preventDefault();
    first?.focus();
  }
});
bulkForm.addEventListener('submit', (event) => {
  event.preventDefault();
  if (bulkBusy || invalid || !keepProof || selected.size === 0) return;
  const reason = bulkReason.value.trim();
  if (reason.length > 0 && reason.length < 3) {
    bulkError.textContent = 'Enter at least 3 characters, or leave the reason empty.';
    bulkError.focus();
    return;
  }
  const positions = [...selected.keys()];
  bulkBusy = true;
  bulkSubmit.disabled = true;
  bulkCancel.disabled = true;
  bulkError.textContent = '';
  bulkRequest = new AbortController();
  void (async () => {
    try {
      const response = await fetch(new URL('keep-requests/bulk', location.href), {
        method: 'POST',
        headers: {
          Authorization: `Bearer ${token}`,
          'X-Notice-Keep-Proof': keepProof,
          'Content-Type': 'application/json',
        },
        credentials: 'omit',
        cache: 'no-store',
        redirect: 'error',
        signal: bulkRequest!.signal,
        body: JSON.stringify({ positions, reason }),
      });
      if (invalid || document.hidden) return;
      if (response.status === 404) {
        bulkError.textContent =
          'The selected items could not be requested. Checking your notice access.';
        bulkError.focus();
        refreshAfterKeep = true;
        return;
      }
      if (!response.ok) {
        bulkError.textContent =
          'The requests could not be sent. Review your selection and try again.';
        bulkError.focus();
        return;
      }
      const result = (await response.json()) as PublicKeepBulkResult;
      if (invalid || document.hidden) return;
      const returned = new Set(result.items.map((item) => item.position));
      if (
        result.requestedCount !== positions.length ||
        returned.size !== positions.length ||
        result.items.length !== positions.length ||
        positions.some((position) => !returned.has(position)) ||
        result.createdCount + result.unchangedCount !== positions.length
      ) {
        bulkError.textContent = 'The response could not be confirmed. Your selection was kept.';
        bulkError.focus();
        return;
      }
      bulkResult.replaceChildren();
      const summary = document.createElement('p');
      summary.textContent = `${result.createdCount} requests created; ${result.unchangedCount} already requested.`;
      const outcomes = document.createElement('ul');
      for (const item of result.items) {
        const row = document.createElement('li');
        row.textContent = `${selected.get(item.position) ?? 'Selected item'}: ${item.status}${item.alreadySubmitted ? ' (already requested)' : ''}`;
        outcomes.append(row);
        selected.delete(item.position);
      }
      bulkResult.append(summary, outcomes);
      bulkDialog.close();
      bulkReason.value = '';
      refreshAfterKeep = false;
      await loadPage(currentCursor);
      bulkResult.focus();
    } catch (error) {
      if (!(error instanceof DOMException && error.name === 'AbortError') && !invalid) {
        bulkError.textContent =
          'The requests could not be confirmed. Try again; existing requests are not reset.';
        bulkError.focus();
      }
    } finally {
      bulkBusy = false;
      bulkSubmit.disabled = false;
      bulkCancel.disabled = false;
      updateSelection();
      if (refreshAfterKeep && !invalid) {
        refreshAfterKeep = false;
        void loadPage(currentCursor);
      }
    }
  })();
});
window.addEventListener('hashchange', () => {
  const parts = location.hash.slice(1).split('.');
  history.replaceState(null, '', location.pathname);
  if (!/^[A-Za-z0-9_-]{43}$/.test(parts[0] ?? '')) return;
  pageRequest?.abort();
  watchRequest?.abort();
  clearBulk();
  token = parts[0]!;
  keepProof = parts.length === 2 && /^[A-Za-z0-9_-]{43}$/.test(parts[1] ?? '') ? parts[1]! : '';
  invalid = false;
  try {
    saveAuthority();
  } catch {
    console.warn('Private notice tab storage is unavailable; reopen the email link after reload.');
  }
  previousCursors = [];
  void loadPage(null).then(watch);
});
function applySearch(): void {
  clearTimeout(searchTimer);
  submittedSearch = search.value.trim();
  previousCursors = [];
  void loadPage(null);
}
search.addEventListener('input', () => {
  clearTimeout(searchTimer);
  submittedSearch = search.value.trim();
  currentCursor = null;
  nextCursor = null;
  previousCursors = [];
  generation++;
  pageRequest?.abort();
  previous.disabled = true;
  next.disabled = true;
  searchTimer = setTimeout(applySearch, 250);
});
filter.addEventListener('change', () => {
  if (!isFilter(filter.value)) return;
  clearTimeout(searchTimer);
  submittedSearch = search.value.trim();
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
  applySearch();
});
pageSize.addEventListener('change', applySearch);
next.addEventListener('click', () => {
  if (!nextCursor) return;
  previousCursors.push(currentCursor);
  void loadPage(nextCursor);
});
previous.addEventListener('click', () => void loadPage(previousCursors.pop() ?? null));
retry.addEventListener('click', () => void loadPage(currentCursor).then(watch));
document.addEventListener('visibilitychange', () => {
  if (document.hidden) {
    clearTimeout(searchTimer);
    generation++;
    pageRequest?.abort();
    clearContent();
  } else if (!invalid) void loadPage(currentCursor).then(watch);
});
window.addEventListener('pageshow', (event) => {
  if (event.persisted && !invalid) {
    clearContent();
    try {
      restoreProof();
    } catch {
      console.warn('Private notice request proof storage is unavailable.');
    }
    void loadPage(currentCursor).then(watch);
  }
});
window.addEventListener('pagehide', () => {
  clearBulk();
  clearTimeout(searchTimer);
  keepProof = '';
  pageRequest?.abort();
  watchRequest?.abort();
  clearContent();
});
if (!/^[A-Za-z0-9_-]{43}$/.test(token)) revoke();
else if (filterHint !== null && !isFilter(filterHint)) {
  form.hidden = false;
  status.textContent = 'That planned-item filter is invalid. Choose a filter, then Search.';
} else void loadPage(null).then(watch);
