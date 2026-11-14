const assert = require('node:assert/strict');
const path = require('node:path');
const { test } = require('node:test');
const loadTypeScript = require('./load-typescript.cjs');
const { CleanupController } = loadTypeScript(
  path.resolve(__dirname, '../src/controllers/cleanup-controller.ts'),
);
const candidate = (i, eligible = true) => ({
  item: {
    key: `title-${i}`,
    title: `Quiet title ${i}`,
    kind: 'movie',
    year: i === 10 ? 1999 : 2020,
  },
  eligible,
  reasons: eligible ? [] : ['Family animation'],
  warnings: [],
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
  canReview: true,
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
    { requestUpdate() {}, addController() {}, notify: (message) => notifications.push(message) },
    {},
    {},
    {},
  );
  let records = Array.from({ length: count }, (_, i) => candidate(i, i % 3 !== 0)),
    submitted,
    certify;
  context.mock.method(globalThis, 'fetch', async (url, options) => {
    const request = new URL(url, 'http://local.test');
    calls.push(request);
    if (request.pathname.includes('/scopes/') && certify) return certify(request, options);
    if (request.pathname.endsWith('/cleanup/selections/preview')) {
      const selected = JSON.parse(options.body).itemKeys;
      return Response.json({
        items: records.filter((record) => selected.includes(record.item.key)),
      });
    }
    if (options.method === 'POST' && request.pathname.endsWith('/cleanup/batches')) {
      submitted = JSON.parse(options.body);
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
    calls,
    notifications,
    setCertification(handler) {
      certify = handler;
    },
    setRecords(value) {
      records = value;
    },
    submitted: () => submitted,
  };
}
const selectPage = (review, selected = true) =>
  review.checkPageSelections(
    review.tvBrowse.listing.state.items,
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
test('overflow bulk leaves the existing selection intact instead of silently truncating a page', async (context) => {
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
  assert.equal(review.state.selected.size, 192);
  assert.match(notifications.at(-1), /No items/);
  for (const row of review.tvBrowse.listing.state.items.slice(0, 8))
    await review.checkTvSelection(row, true, 'browse-v1');
  assert.equal(review.state.selected.size, 200);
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
  review.selectCandidate(root, true);
  assert.deepEqual([...review.state.selected], [root.item.key]);
  review.selectTv(child, false);
  assert.deepEqual([...review.state.selected], []);
});

test('finite selections reject overflow atomically and submit observed inventory digests', async (context) => {
  const { review, submitted } = setup(context);
  const keys = Array.from({ length: 200 }, (_, i) => 'series~tv~1:' + (i + 1));
  const season = {
    key: 'series~tv~1',
    item: candidate(0).item,
    complete: true,
    eligible: true,
    episodeCount: 200,
    episodeKeys: keys,
    fingerprint: 'reviewed-inventory',
    episodeFingerprints: {},
    episodeAssets: {},
    assetKeys: [],
  };
  review.selectTv(season, true);
  review.selectTv(
    { ...season, key: 'other~tv~1:1', episodeCount: 1, episodeKeys: ['other~tv~1:1'] },
    true,
  );
  assert.deepEqual([...review.state.selected], [season.key]);
  await review.createDraft();
  assert.deepEqual(submitted().scopeFingerprints, { [season.key]: 'reviewed-inventory' });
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

test('only a completed eligible explicit certification selects a TV scope', async (context) => {
  const { review, setCertification, calls } = setup(context);
  const row = tvRow();
  let respond;
  setCertification((request, options) => {
    assert.equal(request.searchParams.get('revision'), 'browse-v1');
    assert.equal(options.method, 'POST');
    return new Promise((resolve) => {
      respond = resolve;
    });
  });
  const pending = review.checkTvSelection(row, true, 'browse-v1');
  assert.equal(review.hasSelectionChecks, true);
  assert.equal(review.state.selected.size, 0);
  await flush();
  respond(Response.json(proofFor(row)));
  await pending;
  assert.deepEqual([...review.state.selected], [row.key]);
  assert.equal(review.tvSelections.get(row.key).fingerprint, 'frozen-v1');
  assert.equal(review.hasSelectionChecks, false);
  assert.equal(calls.filter((call) => call.pathname.includes('/scopes/')).length, 1);
  review.clearSelection();
  assert.equal(review.tvSelections.size, 0);
});

test('blocked certification remains unchecked and keeps the actual reason', async (context) => {
  const { review, setCertification } = setup(context);
  const row = tvRow();
  setCertification(() => Response.json(proofFor(row, false)));
  await review.checkTvSelection(row, true, 'browse-v1');
  assert.equal(review.state.selected.size, 0);
  assert.equal(review.tvSelections.size, 0);
  assert.deepEqual(review.selectionIssues.get(row.key), ['Protected: Family']);
});

test('policy change and clear selection suppress even late certification responses', async (context) => {
  const { review, setCertification } = setup(context);
  const row = tvRow();
  let respond;
  setCertification(
    () =>
      new Promise((resolve) => {
        respond = resolve;
      }),
  );
  const pending = review.checkTvSelection(row, true, 'browse-v1');
  await flush();
  review.policyUpdate('inactiveDays', review.state.policy.inactiveDays + 1);
  await flush();
  respond(Response.json(proofFor(row)));
  await pending;
  assert.equal(review.state.selected.size, 0);
  assert.equal(review.tvSelections.size, 0);
  assert.equal(review.hasSelectionChecks, false);
});

test('revision rejection neither stores stale proof nor clears other frozen selections', async (context) => {
  const { review, setCertification } = setup(context);
  const row = tvRow();
  review.selectCandidate(candidate(5), true);
  setCertification(() => Response.json({ error: 'Catalog revision changed.' }, { status: 409 }));
  await review.checkTvSelection(row, true, 'old-revision');
  assert.deepEqual([...review.state.selected], ['title-5']);
  assert.equal(review.tvSelections.has(row.key), false);
  assert.match(review.selectionIssues.get(row.key)[0], /Reload this list/);
});

test('known ancestor rejection cancels an in-flight child check and a late eligible reply cannot restore it', async (context) => {
  const { review, setCertification } = setup(context);
  const row = {
    ...tvRow(),
    eligibility: eligibility(),
    root: { key: 'series', title: 'Harbor', kind: 'series' },
  };
  let respond;
  setCertification(
    () =>
      new Promise((resolve) => {
        respond = resolve;
      }),
  );
  const pending = review.checkTvSelection(row, true, 'browse-v1');
  await flush();
  review.observeDiscovery([
    {
      ...row,
      key: 'series',
      kind: 'series',
      eligibility: {
        ...eligibility(false),
        ownReasons: [
          {
            code: 'recentActivity',
            message: 'Series has recent activity',
            scopeKey: 'series',
            kind: 'series',
          },
        ],
      },
    },
  ]);
  assert.equal(review.hasSelectionChecks, false);
  respond(Response.json(proofFor(row)));
  await pending;
  assert.equal(review.state.selected.size, 0);
  assert.match(review.selectionIssues.get(row.key)[0], /read-only/);
  await review.checkTvSelection(row, true, 'browse-v1');
  assert.equal(review.state.selected.size, 0);
});
test('one blocked leaf does not disable its sibling; unknown broad certification permits a finite child check', async (context) => {
  const { review, setCertification } = setup(context);
  const row = { ...tvRow(), eligibility: eligibility(), root: { key: 'series' } };
  review.observeDiscovery([
    { ...row, key: 'series~tv~1:2', eligibility: eligibility(false) },
    {
      ...row,
      key: 'series~tv~1',
      kind: 'season',
      canReview: false,
      canReviewReason: 'selection-limit',
      episodeCount: 500,
      eligibility: eligibility(),
    },
  ]);
  assert.equal(review.policyBlocked(row), false);
  setCertification(() => Response.json(proofFor(row)));
  await review.checkTvSelection(row, true, 'browse-v1');
  assert.deepEqual([...review.state.selected], [row.key]);
});
test('whole-series selection uses its own preview contract without finite episode certification', async (context) => {
  const { review, calls, setRecords } = setup(context);
  const whole = { ...candidate(1), item: { ...candidate(1).item, kind: 'series' } };
  setRecords([whole]);
  await review.loadCandidates();
  const row = { ...review.tvBrowse.listing.state.items[0], kind: 'series', episodeCount: 500 };
  await review.checkTvSelection(row, true, 'browse-v1');
  assert.deepEqual([...review.state.selected], [whole.item.key]);
  assert.ok(calls.some((call) => call.pathname.endsWith('/cleanup/selections/preview')));
  assert.equal(
    calls.some((call) => call.pathname.includes('/scopes/')),
    false,
  );
});

test('unknown-number source keys use explicit ancestry when displaying and clearing a whole-series selection', async (context) => {
  const { review } = setup(context);
  const root = { ...candidate(1), item: { ...candidate(1).item, key: 'series', kind: 'series' } };
  review.selectCandidate(root, true);
  const row = {
    ...tvRow(),
    key: 'series~unmapped~exact-source',
    canReview: false,
    seasonNumber: null,
    episodeNumber: null,
  };
  assert.equal(review.tvSelected(row.key, row.rootKey), true);
  await review.checkTvSelection(row, false, 'browse-v1');
  assert.equal(review.state.selected.size, 0);
  assert.equal(review.tvSelections.size, 0);
});

test('known safeguard blockers prevent direct and bulk selection without starting certification', async (context) => {
  const { review, calls, setRecords } = setup(context);
  setRecords([candidate(1), candidate(2)]);
  await review.loadCandidates();
  const blocked = {
    ...review.tvBrowse.listing.state.items[0],
    eligibility: {
      ...eligibility(true),
      blockingReasons: ['Protected by an active preservation rule'],
    },
  };
  const allowed = review.tvBrowse.listing.state.items[1];
  const before = calls.length;
  await review.checkTvSelection(blocked, true, 'browse-v1');
  assert.equal(calls.length, before);
  review.selectCandidate({ ...candidate(1), eligibility: blocked.eligibility }, true);
  assert.equal(review.state.selected.size, 0);
  await review.checkPageSelections([blocked, allowed], 'browse-v1', true);
  assert.deepEqual([...review.state.selected], [allowed.key]);
});

test('a new exact safeguard cancels late selection proof without disabling sibling seasons', async (context) => {
  const { review, setCertification } = setup(context);
  const row = { ...tvRow(), eligibility: eligibility(true) };
  let respond;
  setCertification(
    () =>
      new Promise((resolve) => {
        respond = resolve;
      }),
  );
  const pending = review.checkTvSelection(row, true, 'browse-v1');
  await flush();
  review.observeDiscovery([
    { ...row, eligibility: { ...eligibility(true), blockingReasons: ['Pending keep request'] } },
  ]);
  assert.equal(review.hasSelectionChecks, false);
  respond(Response.json(proofFor(row)));
  await pending;
  assert.equal(review.state.selected.size, 0);
  assert.equal(review.policyBlocked({ ...row, key: 'series~tv~2:1', seasonNumber: 2 }), false);
});
