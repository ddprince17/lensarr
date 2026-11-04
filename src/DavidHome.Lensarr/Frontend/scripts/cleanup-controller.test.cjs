const assert = require('node:assert/strict');
const path = require('node:path');
const { test } = require('node:test');
const loadTypeScript = require('./load-typescript.cjs');
const { CleanupController } = loadTypeScript(
  path.resolve(__dirname, '../src/controllers/cleanup-controller.ts'),
);
const candidate = (i, eligible = true) => ({
  item: { key: `title-${i}`, title: `Quiet title ${i}`, year: i === 10 ? 1999 : 2020 },
  eligible,
  reasons: eligible ? [] : ['Family animation'],
  warnings: [],
});
const page = (items, nextCursor = null) => ({
  items,
  hasMore: Boolean(nextCursor),
  nextCursor,
  pageSize: 24,
});
const flush = () => new Promise((resolve) => setImmediate(resolve));
function setup(context, count = 72) {
  const notifications = [];
  const review = new CleanupController(
    { requestUpdate() {}, addController() {}, notify: (message) => notifications.push(message) },
    {},
    {},
    {},
  );
  let records = Array.from({ length: count }, (_, i) => candidate(i, i % 3 !== 0));
  let submitted;
  const calls = [];
  context.mock.method(globalThis, 'fetch', async (url, options) => {
    const request = new URL(url, 'http://local.test');
    calls.push(request);
    if (options.method === 'POST' && request.pathname.endsWith('/cleanup/batches')) {
      submitted = JSON.parse(options.body);
      return Response.json({ id: 'reviewed-batch' });
    }
    if (!request.pathname.endsWith('/preview')) return Response.json(page([]));
    const q = request.searchParams,
      search = (q.get('search') || '').trim().toLowerCase();
    const matches = records.filter(
      (x) =>
        (q.get('showBlocked') === 'true' || x.eligible) &&
        `${x.item.title} ${x.item.year} ${x.reasons.join(' ')}`.toLowerCase().includes(search),
    );
    const offset = Number(q.get('cursor') || 0),
      size = Number(q.get('pageSize'));
    return Response.json(
      page(
        matches.slice(offset, offset + size),
        offset + size < matches.length ? String(offset + size) : null,
      ),
    );
  });
  return {
    review,
    calls,
    notifications,
    setRecords(value) {
      records = value;
    },
    submitted: () => submitted,
  };
}

test('cleanup receives bounded pages and forwards filters and page size to the server', async (context) => {
  const { review, calls } = setup(context);
  await review.loadCandidates();
  assert.equal(review.state.candidates.length, 24);
  await review.listing.navigate(1);
  assert.equal(review.listing.state.page, 2);
  assert.equal(calls.at(-1).searchParams.get('cursor'), '24');
  review.showBlockedCandidates(true);
  await flush();
  assert.equal(review.listing.state.page, 1);
  assert.equal(calls.at(-1).searchParams.get('showBlocked'), 'true');
  await review.listing.resize(48);
  assert.equal(review.state.candidates.length, 48);
  assert.equal(calls.at(-1).searchParams.has('cursor'), false);
  review.hostDisconnected();
});
test('server search preserves selections from another page', async (context) => {
  const { review, calls } = setup(context);
  await review.loadCandidates();
  review.selectCandidate(review.state.candidates[0], true);
  const selected = [...review.state.selected];
  review.state.search = '1999';
  await review.loadCandidates();
  assert.equal(review.state.candidates[0].item.key, 'title-10');
  assert.equal(calls.at(-1).searchParams.get('search'), '1999');
  review.state.search = 'Family animation';
  review.state.showBlocked = true;
  await review.loadCandidates();
  assert.ok(review.state.candidates.every((x) => !x.eligible));
  assert.deepEqual([...review.state.selected], selected);
});
test('selects and deselects only eligible rows on the received page', async (context) => {
  const { review } = setup(context);
  review.state.showBlocked = true;
  await review.loadCandidates();
  review.selectCandidatePage(true);
  const first = [...review.state.selected];
  assert.equal(first.length, 16);
  assert.ok(first.every((key) => Number(key.split('-')[1]) < 24));
  await review.listing.navigate(1);
  review.selectCandidatePage(true);
  assert.equal(review.state.selected.size, 32);
  review.selectCandidatePage(false);
  assert.deepEqual([...review.state.selected], first);
  review.selectCandidate(candidate(0, false), true);
  assert.ok(!review.state.selected.has('title-0'));
});
test('caps cross-page selections at 200 and allows replacement', async (context) => {
  const { review, setRecords } = setup(context, 250);
  setRecords(Array.from({ length: 250 }, (_, i) => candidate(i)));
  await review.listing.resize(96);
  review.selectCandidatePage(true);
  await review.listing.navigate(1);
  review.selectCandidatePage(true);
  await review.listing.navigate(1);
  review.selectCandidatePage(true);
  review.selectCandidate(candidate(249), true);
  assert.equal(review.state.selected.size, 200);
  assert.ok(!review.state.selected.has('title-249'));
  review.selectCandidate(candidate(0), false);
  review.selectCandidatePage(true);
  assert.ok(review.state.selected.has('title-200'));
  assert.equal(review.state.selected.size, 200);
});
test('refresh drops visible ineligible selections and explicit preview clears the selection', async (context) => {
  const { review, setRecords } = setup(context);
  setRecords([candidate(1), candidate(2), candidate(3)]);
  await review.loadCandidates();
  review.selectCandidatePage(true);
  setRecords([candidate(1), candidate(2, false)]);
  review.state.showBlocked = true;
  await review.loadCandidates();
  assert.deepEqual([...review.state.selected], ['title-1', 'title-3']);
  await review.previewCleanup();
  assert.equal(review.state.selected.size, 0);
  assert.equal(review.listing.state.page, 1);
});
test('draft submits exactly the explicit cross-page selection for server revalidation', async (context) => {
  const { review, setRecords, submitted } = setup(context);
  setRecords(Array.from({ length: 60 }, (_, i) => candidate(i)));
  await review.loadCandidates();
  review.selectCandidate(review.state.candidates[0], true);
  await review.listing.navigate(1);
  review.selectCandidate(review.state.candidates[0], true);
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
