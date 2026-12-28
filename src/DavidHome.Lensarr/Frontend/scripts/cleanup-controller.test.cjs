const assert = require('node:assert/strict');
const path = require('node:path');
const { test } = require('node:test');
const loadTypeScript = require('./load-typescript.cjs');
const { CleanupController } = loadTypeScript(
  path.resolve(__dirname, '../src/controllers/cleanup-controller.ts'),
);
const { readCleanupPlanOwners } = loadTypeScript(
  path.resolve(__dirname, '../src/services/cleanup-plan-ownership.ts'),
);
const candidate = (i, eligible = true, activePlan = null) => ({
  item: {
    key: `title-${i}`,
    title: `Quiet title ${i}`,
    kind: 'movie',
    year: i === 10 ? 1999 : 2020,
  },
  eligible,
  reasons: eligible ? [] : ['Family animation'],
  warnings: [],
  activePlan,
});
const eligibility = (pass = null) => ({
  policyEligible: pass,
  ownReasons: [],
  ancestorPolicyEligible: null,
  ancestorReasons: [],
});
const toHit = (candidate) => ({
  ...candidate,
  ...candidate.item,
  rootKey: candidate.item.key,
  root: candidate.item,
  displayTitle: candidate.item.title,
  seasonNumber: null,
  episodeNumber: null,
  kind: 'movie',
  canReview: candidate.eligible,
  preparedSelection: {
    ...candidate,
    key: candidate.item.key,
    complete: candidate.eligible,
    fingerprint: 'inventory-' + candidate.item.key,
    revision: 'browse-v1',
    episodeCount: 0,
    episodeKeys: [],
    episodeFingerprints: {},
    episodeAssets: {},
    assetKeys: [],
    sourceItemIds: [],
    sourceLabels: {},
    activePlan: candidate.activePlan,
  },
  eligibility: {
    ...eligibility(candidate.eligible),
    ownReasons: candidate.reasons.map((message) => ({
      code: 'preserved',
      message,
      scopeKey: candidate.item.key,
      kind: 'movie',
    })),
  },
  episodeCount: 0,
});
const page = (items, nextCursor = null) => ({
  items,
  hasMore: !!nextCursor,
  nextCursor,
  pageSize: 24,
});
const flush = () => new Promise((resolve) => setImmediate(resolve));
function setup(context, count = 72) {
  const notifications = [],
    calls = [];
  const review = new CleanupController(
    (workspace = {
      requestUpdate() {},
      addController() {},
      notify: (message) => notifications.push(message),
      modal: null,
      error: '',
    }),
    {},
    {},
    {},
  );
  let records = Array.from({ length: count }, (_, i) => candidate(i, i % 3 !== 0)),
    submitted,
    certify,
    createConflict,
    createStatus = 409;
  context.mock.method(globalThis, 'fetch', async (url, options) => {
    const request = new URL(url, 'http://local.test');
    calls.push(request);
    if (request.pathname.includes('/scopes/') && certify) return certify(request, options);
    if (request.pathname.endsWith('/cleanup/selections/preview')) {
      const selected = JSON.parse(options.body).itemKeys;
      return Response.json({
        items: records
          .filter((record) => selected.includes(record.item.key))
          .map((record) => ({ item: record.item, activePlan: record.activePlan })),
      });
    }
    if (options.method === 'POST' && /\/cleanup\/batches\/[^/]+\/review$/.test(request.pathname))
      return Response.json({
        batchId: 'reviewed-batch',
        batchRevision: 1,
        requestedGeneration: 1,
        completedGeneration: null,
        status: 'queued',
        phase: 'Preparing',
        eligibleAt: null,
        checkedAt: null,
        expiresAt: null,
        waitRemainingSeconds: 0,
        stale: false,
        canConfirm: false,
        totalCount: 1,
        eligibleCount: 1,
        reviewId: null,
      });
    if (options.method === 'POST' && request.pathname.endsWith('/cleanup/batches')) {
      submitted = JSON.parse(options.body);
      if (createConflict) return Response.json(createConflict, { status: createStatus });
      return Response.json({ id: 'reviewed-batch' });
    }
    if (!request.pathname.endsWith('/tv/discover/preview')) return Response.json(page([]));
    const q = request.searchParams,
      search = (q.get('search') || '').trim().toLowerCase();
    const matches = records.filter(
      (x) =>
        (q.get('showBlocked') === 'true' || x.eligible) &&
        `${x.item.title} ${x.item.year} ${x.reasons.join(' ')}`.toLowerCase().includes(search),
    );
    const offset = Number(q.get('cursor') || 0),
      size = Number(q.get('pageSize'));
    return Response.json({
      ...page(
        matches.slice(offset, offset + size).map(toHit),
        offset + size < matches.length ? String(offset + size) : null,
      ),
      totalCount: matches.length,
      revision: 'browse-v1',
    });
  });
  return {
    review,
    workspace,
    calls,
    notifications,
    setCertification(handler) {
      certify = handler;
    },
    setRecords(value) {
      records = value;
    },
    setCreateConflict(value, status = 409) {
      createConflict = value;
      createStatus = status;
    },
    submitted: () => submitted,
  };
}
const selectPage = (review, selected = true) =>
  review.checkPageSelections(
    review.tvBrowse.listing.state.items.filter((row) =>
      review.preparedSelection(row, review.tvBrowse.state.revision),
    ),
    review.tvBrowse.state.revision,
    selected,
  );

test('cleanup discovery forwards policy/show-ineligible and bounded page size, resets cursor on toggles', async (context) => {
  const { review, calls } = setup(context);
  await review.loadCandidates();
  assert.equal(review.tvBrowse.listing.state.items.length, 24);
  await review.tvBrowse.listing.navigate(1);
  assert.equal(calls.at(-1).searchParams.get('cursor'), '24');
  review.showBlockedCandidates(true);
  await flush();
  assert.equal(review.tvBrowse.listing.state.page, 1);
  assert.equal(calls.at(-1).searchParams.get('showBlocked'), 'true');
  await review.tvBrowse.listing.resize(48);
  assert.equal(review.tvBrowse.listing.state.items.length, 48);
  assert.equal(calls.at(-1).searchParams.has('cursor'), false);
  review.hostDisconnected();
});
test('confirmation requires the current plan, generation, page and typed phrase', async (context) => {
  const { review, calls } = setup(context);
  const state = review.state;
  state.actionBatch = { id: 'selected', revision: 2 };
  state.reviewStatus = {
    batchId: 'selected',
    batchRevision: 2,
    reviewId: 'one-use',
    completedGeneration: 4,
    requestedGeneration: 4,
    status: 'current',
    eligibleCount: 1,
    canConfirm: true,
    stale: false,
  };
  state.reviewItems = { batchRevision: 2, generation: 4, stale: false };
  assert.equal(review.canConfirmReview, true);
  await assert.rejects(review.executeBatch(), /DELETE MEDIA/);
  state.executionConfirmation = 'DELETE MEDIA';
  for (const [key, change] of [
    ['actionBatch', { id: 'other' }],
    ['actionBatch', { revision: 3 }],
    ['reviewItems', { stale: true }],
    ['reviewItems', { generation: 3 }],
    ['reviewItems', { batchRevision: 1 }],
    ['reviewStatus', { requestedGeneration: 5 }],
    ['reviewStatus', { status: 'queued' }],
    ['reviewStatus', { eligibleCount: 0 }],
  ]) {
    const initial = state[key];
    state[key] = { ...initial, ...change };
    assert.equal(review.canConfirmReview, false);
    await assert.rejects(review.executeBatch(), /DELETE MEDIA/);
    state[key] = initial;
  }
  assert.equal(
    calls.some((request) => request.pathname.endsWith('/execute')),
    false,
  );
  review.hostDisconnected();
});
test('review refresh sets busy synchronously and ignores button mash while queued or loading', async (context) => {
  const { review, calls, workspace } = setup(context);
  workspace.modal = 'cleanupReview';
  review.state.actionBatch = { id: 'batch-1', revision: 1 };
  review.state.reviewStatus = {
    batchId: 'batch-1',
    batchRevision: 1,
    requestedGeneration: 1,
    completedGeneration: null,
    status: 'stale',
    phase: '',
    eligibleAt: null,
    checkedAt: null,
    expiresAt: null,
    waitRemainingSeconds: 0,
    stale: true,
    canConfirm: false,
    totalCount: 1,
    eligibleCount: 0,
    reviewId: null,
  };
  const first = review.refreshExecutionReview();
  assert.equal(review.state.reviewLoading, true);
  const second = review.refreshExecutionReview();
  await Promise.all([first, second]);
  assert.equal(
    calls.filter((request) => /\/cleanup\/batches\/[^/]+\/review$/.test(request.pathname)).length,
    1,
  );
  assert.equal(review.state.reviewStatus.status, 'queued');
  await review.refreshExecutionReview();
  assert.equal(
    calls.filter((request) => /\/cleanup\/batches\/[^/]+\/review$/.test(request.pathname)).length,
    1,
  );
  review.cancelReview();
  review.hostDisconnected();
});
test('global server search and view changes preserve exact off-page whole-title selections', async (context) => {
  const { review, calls } = setup(context);
  await review.loadCandidates();
  await review.checkTvSelection(review.tvBrowse.listing.state.items[0], true, 'browse-v1');
  const selected = [...review.state.selected];
  review.state.search = '1999';
  await review.loadCandidates();
  assert.equal(review.tvBrowse.listing.state.items[0].key, 'title-10');
  assert.equal(calls.at(-1).searchParams.get('search'), '1999');
  await review.setView('episodes');
  assert.deepEqual([...review.state.selected], selected);
  assert.equal(calls.at(-1).searchParams.get('view'), 'episodes');
});
test('page bulk checks only reviewable policy-allowed exact roots; deselection remains available', async (context) => {
  const { review } = setup(context);
  review.state.showBlocked = true;
  await review.loadCandidates();
  await selectPage(review);
  const first = [...review.state.selected];
  assert.equal(first.length, 16);
  assert.ok(first.every((key) => Number(key.split('-')[1]) < 24));
  await review.tvBrowse.listing.navigate(1);
  await selectPage(review);
  assert.equal(review.state.selected.size, 32);
  await selectPage(review, false);
  assert.deepEqual([...review.state.selected], first);
  review.selectCandidate(candidate(0, false), true);
  assert.ok(!review.state.selected.has('title-0'));
});
test('select all spans pages beyond 200 without truncating verified selection', async (context) => {
  const { review, setRecords, notifications } = setup(context, 250);
  setRecords(Array.from({ length: 250 }, (_, i) => candidate(i)));
  await review.loadCandidates();
  await review.tvBrowse.listing.resize(96);
  await selectPage(review);
  await review.tvBrowse.listing.navigate(1);
  await selectPage(review);
  assert.equal(review.state.selected.size, 192);
  await review.tvBrowse.listing.navigate(1);
  await selectPage(review);
  assert.equal(review.state.selected.size, 250);
  assert.deepEqual(notifications, []);
});
test('fresh known policy rejection marks selected targets and blocks drafts without discarding them', async (context) => {
  const { review, setRecords } = setup(context);
  setRecords([candidate(1), candidate(2), candidate(3)]);
  await review.loadCandidates();
  await selectPage(review);
  setRecords([candidate(1), candidate(2, false)]);
  review.state.showBlocked = true;
  await review.loadCandidates();
  assert.deepEqual([...review.state.selected], ['title-1', 'title-2', 'title-3']);
  assert.equal(review.hasBlockedSelections, true);
  await assert.rejects(review.createDraft(), /Review the selected scopes/);
  await review.previewCleanup();
  assert.equal(review.state.selected.size, 0);
});
test('draft submits only explicit cross-page selected roots for fresh server revalidation', async (context) => {
  const { review, setRecords, submitted } = setup(context);
  setRecords(Array.from({ length: 60 }, (_, i) => candidate(i)));
  await review.loadCandidates();
  await review.checkTvSelection(review.tvBrowse.listing.state.items[0], true, 'browse-v1');
  await review.tvBrowse.listing.navigate(1);
  await review.checkTvSelection(review.tvBrowse.listing.state.items[0], true, 'browse-v1');
  await review.createDraft();
  assert.deepEqual(submitted().itemKeys, ['title-0', 'title-24']);
  assert.equal(review.state.selected.size, 0);
  assert.equal(review.state.tab, 'batches');
});

test('active ownership blocks new selection while an existing selection can be removed', async (context) => {
  const { review, calls, setRecords } = setup(context);
  const owner = {
    itemKey: 'title-1',
    owningPlanId: 'plan-1',
    owningPlanName: 'Current cleanup',
    ownerCount: 1,
    indexReady: true,
  };
  setRecords([candidate(1, true, owner)]);
  await review.loadCandidates();
  const row = review.tvBrowse.listing.state.items[0];
  const before = calls.length;
  assert.equal(review.preparedSelection(row, 'browse-v1'), null);
  review.checkTvSelection(row, true, 'browse-v1');
  assert.equal(review.state.selected.size, 0);
  assert.equal(calls.length, before, 'selection changes issue no validation requests');

  setRecords([candidate(1)]);
  await review.loadCandidates();
  const selectable = review.tvBrowse.listing.state.items[0];
  review.checkTvSelection(selectable, true, 'browse-v1');
  setRecords([candidate(1, true, owner)]);
  await review.loadCandidates();
  assert.deepEqual([...review.state.selected], ['title-1']);
  assert.equal(review.hasBlockedSelections, true);
  review.checkTvSelection(review.tvBrowse.listing.state.items[0], false, 'browse-v1');
  assert.equal(review.state.selected.size, 0);
});

test('active-plan create conflicts retain selected scopes until an explicit ownership refresh', async (context) => {
  const { review, calls, setCreateConflict, setRecords } = setup(context);
  const owner = {
    itemKey: 'title-1',
    owningPlanId: 'plan-1',
    owningPlanName: 'Current cleanup',
    ownerCount: 2,
    indexReady: true,
  };
  setRecords([candidate(1)]);
  await review.loadCandidates();
  review.checkTvSelection(review.tvBrowse.listing.state.items[0], true, 'browse-v1');
  const selected = [...review.state.selected];
  setCreateConflict({ error: 'Selected scopes are already planned.', cleanupPlans: [owner] });
  await assert.rejects(review.createDraft(), /already planned/);
  assert.deepEqual([...review.state.selected], selected);
  assert.deepEqual(review.state.ownershipConflicts, [owner]);
  const creates = calls.filter((request) => request.pathname.endsWith('/cleanup/batches'));
  assert.equal(creates.length, 1);

  review.selectionIssues.set('title-1', ['The previously verified scope changed.']);
  setRecords([candidate(1, true, owner)]);
  await review.refreshOwnershipCandidates();
  assert.deepEqual([...review.state.selected], selected);
  assert.deepEqual(review.state.ownershipConflicts, [owner]);
  assert.deepEqual(review.selectionIssues.get('title-1'), [
    'The previously verified scope changed.',
    'This scope is already in an active cleanup plan. Remove it before creating a draft.',
  ]);
  assert.equal(calls.filter((request) => request.pathname.endsWith('/cleanup/batches')).length, 1);

  setRecords([candidate(1)]);
  await review.refreshOwnershipCandidates();
  assert.deepEqual([...review.state.selected], selected);
  assert.deepEqual(review.state.ownershipConflicts, []);
  assert.deepEqual(review.selectionIssues.get('title-1'), [
    'The previously verified scope changed.',
  ]);
  assert.equal(calls.filter((request) => request.pathname.endsWith('/cleanup/batches')).length, 1);
});

test('multiple active-plan details request a bounded page with repeated policy library IDs', async (context) => {
  let requestUrl;
  context.mock.method(globalThis, 'fetch', async (url) => {
    requestUrl = new URL(url, 'http://local.test');
    return Response.json({ items: [], hasMore: false, nextCursor: null, pageSize: 25 });
  });
  await readCleanupPlanOwners(
    'show~tv~1',
    ['plex:movies', 'jellyfin:series'],
    'cursor-next',
    new AbortController().signal,
  );
  assert.equal(requestUrl.pathname, '/api/v1/cleanup/ownership/plans');
  assert.equal(requestUrl.searchParams.get('itemKey'), 'show~tv~1');
  assert.equal(requestUrl.searchParams.get('pageSize'), '25');
  assert.equal(requestUrl.searchParams.get('cursor'), 'cursor-next');
  assert.deepEqual(requestUrl.searchParams.getAll('libraryIds'), [
    'plex:movies',
    'jellyfin:series',
  ]);
});
test('finite season narrowing removes the parent and whole-series scope never survives a child edit', (context) => {
  const { review } = setup(context);
  const root = candidate(0);
  const keys = [1, 2, 3].map((number) => root.item.key + '~tv~1:' + number);
  const season = {
    key: root.item.key + '~tv~1',
    item: root.item,
    complete: true,
    eligible: true,
    episodeCount: 3,
    episodeKeys: keys,
    fingerprint: 'season-inventory',
    episodeFingerprints: Object.fromEntries(keys.map((key) => [key, 'fingerprint-' + key])),
    episodeAssets: {},
    assetKeys: ['a', 'b', 'c'],
  };
  const child = {
    ...season,
    key: keys[0],
    episodeCount: 1,
    episodeKeys: [keys[0]],
    fingerprint: 'child-inventory',
  };
  review.selectTv(season, true);
  assert.equal(
    review.tvSelected(root.item.key + '~tv~1:99'),
    false,
    'New children must not join the frozen season.',
  );
  review.selectTv(child, false);
  assert.deepEqual([...review.state.selected], keys.slice(1));
  assert.equal(review.partialEpisodeCount, 2);
  review.selectTv({ ...season, key: root.item.key }, true);
  assert.deepEqual([...review.state.selected], [root.item.key]);
  review.selectTv(child, false);
  assert.deepEqual([...review.state.selected], keys.slice(1));
});

test('finite selections above 200 retain exact scope proofs and submit observed inventory digests', async (context) => {
  const { review, submitted } = setup(context);
  const keys = Array.from({ length: 401 }, (_, i) => 'series~tv~1:' + (i + 1));
  const season = {
    key: 'series~tv~1',
    item: candidate(0).item,
    complete: true,
    eligible: true,
    episodeCount: 401,
    episodeKeys: keys,
    fingerprint: 'reviewed-inventory',
    episodeFingerprints: {},
    episodeAssets: {},
    assetKeys: [],
  };
  review.selectTv(season, true);
  review.selectTv(
    {
      ...season,
      key: 'other~tv~1:1',
      episodeCount: 1,
      episodeKeys: ['other~tv~1:1'],
      fingerprint: 'other-inventory',
    },
    true,
  );
  assert.deepEqual([...review.state.selected], [season.key, 'other~tv~1:1']);
  assert.equal(review.partialEpisodeCount, 402);
  await review.createDraft();
  assert.deepEqual(submitted().scopeFingerprints, {
    [season.key]: 'reviewed-inventory',
    'other~tv~1:1': 'other-inventory',
  });
});

const tvRow = () => ({
  key: 'series~tv~1:1',
  rootKey: 'series',
  rootTitle: 'Harbor',
  kind: 'episode',
  seasonNumber: 1,
  episodeNumber: 1,
  episodeCount: 1,
  sourceCount: 1,
  canReview: true,
  item: { ...candidate(1).item, key: 'series~tv~1:1', scopeKind: 'episode' },
});
const proofFor = (row, eligible = true) => ({
  ...row,
  complete: true,
  eligible,
  reasons: eligible ? [] : ['Protected: Family'],
  warnings: [],
  fingerprint: 'frozen-v1',
  episodeKeys: [row.key],
  episodeFingerprints: {},
  episodeAssets: {},
  sourceItemIds: ['exact-source'],
  assetKeys: ['asset'],
  sourceLabels: {},
});

test('prepared checkbox and page selection are synchronous and issue zero requests', async (context) => {
  const { review, calls } = setup(context);
  await review.loadCandidates();
  const rows = review.tvBrowse.listing.state.items;
  const before = calls.length;
  review.checkTvSelection(rows[0], true, 'browse-v1');
  assert.deepEqual([...review.state.selected], [rows[0].key]);
  review.checkPageSelections(rows, 'browse-v1', true);
  assert.equal(review.state.selected.size, 24);
  assert.equal(calls.length, before);
  assert.equal(review.hasSelectionChecks, false);
  review.checkPageSelections(rows, 'browse-v1', false);
  assert.equal(review.state.selected.size, 0);
  assert.equal(calls.length, before);
});

test('missing, failed, stale revision and stale policy proofs never become selected', (context) => {
  const { review, calls } = setup(context);
  const row = tvRow();
  row.preparedSelection = { ...proofFor(row), revision: 'browse-v1' };
  row.preparedPolicyKey = JSON.stringify(review.state.policy);
  for (const invalid of [
    { ...row, preparedSelection: null },
    { ...row, preparedSelection: { ...row.preparedSelection, complete: false } },
    { ...row, preparedSelection: { ...row.preparedSelection, eligible: false } },
    { ...row, preparedSelection: { ...row.preparedSelection, revision: 'older' } },
    { ...row, preparedPolicyKey: 'older-policy' },
  ])
    review.checkTvSelection(invalid, true, 'browse-v1');
  assert.equal(review.state.selected.size, 0);
  assert.equal(calls.length, 0);
  review.checkTvSelection(row, true, 'browse-v1');
  assert.deepEqual([...review.state.selected], [row.key]);
  review.policyUpdate('inactiveDays', 500);
  review.checkTvSelection(row, true, 'browse-v1');
  assert.equal(review.state.selected.size, 0);
  assert.equal(calls.length, 0);
});

test('known ancestor and exact safeguards block prepared direct and bulk selection without affecting siblings', (context) => {
  const { review, calls } = setup(context);
  const row = tvRow();
  const prepared = (value) => ({
    ...value,
    eligibility: eligibility(true),
    preparedSelection: { ...proofFor(value), revision: 'browse-v1' },
    preparedPolicyKey: JSON.stringify(review.state.policy),
  });
  const first = prepared(row);
  const sibling = prepared({ ...row, key: 'series~tv~2:1', seasonNumber: 2 });
  review.observeDiscovery([
    {
      ...first,
      key: 'series~tv~1',
      kind: 'season',
      eligibility: { ...eligibility(false), blockingReasons: ['Protected'] },
    },
  ]);
  review.checkTvSelection(first, true, 'browse-v1');
  review.checkPageSelections([first, sibling], 'browse-v1', true);
  assert.equal(review.state.selected.size, 0, 'A mixed invalid page must roll back atomically.');
  review.checkPageSelections([sibling], 'browse-v1', true);
  assert.deepEqual([...review.state.selected], [sibling.key]);
  assert.equal(calls.length, 0);
});

test('whole-series proof freezes membership and counts, including after off-page discovery', (context) => {
  const { review, calls } = setup(context);
  const episodes = [1, 2].map((n) => 'series~tv~1:' + n);
  const row = { ...tvRow(), key: 'series', kind: 'series', episodeCount: 2 };
  row.preparedSelection = {
    ...proofFor(row),
    revision: 'browse-v1',
    episodeCount: 2,
    episodeKeys: episodes,
    episodeFingerprints: Object.fromEntries(episodes.map((key) => [key, key])),
  };
  row.preparedPolicyKey = JSON.stringify(review.state.policy);
  review.checkTvSelection(row, true, 'browse-v1');
  assert.equal(review.partialEpisodeCount, 2);
  assert.equal(review.selectedEpisodes('series', 1), 2);
  assert.equal(review.tvSelected('series~tv~1:99', 'series'), false);
  assert.equal(review.tvSelected(episodes[0], 'series'), true);
  assert.equal(calls.length, 0);
});

test('busy draft preserves exact selection and makes no automatic retry or follow-up request', async (context) => {
  const { review, calls, setCreateConflict } = setup(context);
  review.state.selected = new Set(['title-1', 'title-2']);
  setCreateConflict(
    { error: 'Library data is being saved. No draft was created. Try again after sync finishes.' },
    503,
  );
  await assert.rejects(review.createDraft(), /No draft was created/);
  assert.deepEqual([...review.state.selected], ['title-1', 'title-2']);
  assert.equal(calls.length, 1);
});

test('confirmed draft clears selection before a failed follow-up and reports the successful mutation', async (context) => {
  const { review, calls } = setup(context);
  review.state.selected = new Set(['title-1', 'title-2']);
  context.mock.method(review, 'loadSummary', async () => {
    throw new Error('reload failed');
  });
  await assert.rejects(review.createDraft(), /Draft was created.*Do not create/i);
  assert.equal(review.state.selected.size, 0);
  assert.equal(review.state.tab, 'batches');
  assert.equal(
    calls.filter((url) => url.pathname.endsWith('/cleanup/batches') && !url.search).length,
    1,
  );
});

test('unconfirmed server failure never promises rollback or automatically resubmits', async (context) => {
  const { review, calls, setCreateConflict } = setup(context);
  review.state.selected = new Set(['title-1', 'title-2']);
  setCreateConflict(
    { error: 'The operation failed. Check configuration and connection health.' },
    500,
  );
  await assert.rejects(review.createDraft(), /could not be confirmed.*Check active plans/i);
  assert.equal(review.state.selected.size, 2);
  assert.equal(calls.length, 1);
});
