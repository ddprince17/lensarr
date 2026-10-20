const assert = require('node:assert/strict');
const path = require('node:path');
const { test } = require('node:test');
const loadTypeScript = require('./load-typescript.cjs');
const { CleanupController } = loadTypeScript(
  path.resolve(__dirname, '../src/controllers/cleanup-controller.ts'),
);

function candidate(index, eligible = true) {
  return {
    item: {
      key: `title-${index}`,
      title: `Quiet title ${index}`,
      year: index === 10 ? 1999 : 2020,
    },
    eligible,
    reasons: eligible ? [] : ['Preservation rule: Family animation'],
    warnings: [],
  };
}

function controller(candidates = []) {
  const instance = new CleanupController(
    { requestUpdate() {}, addController() {} },
    { async loadDirectory() {} },
    {},
  );
  instance.state.candidates = candidates;
  return instance;
}

test('pages eligible and excluded results with accurate totals and clamped boundaries', () => {
  const review = controller(
    Array.from({ length: 72 }, (_, index) => candidate(index, index % 3 !== 0)),
  );
  assert.equal(review.candidatePage.total, 48);
  assert.equal(review.candidatePage.items.length, 25);
  assert.equal(review.candidatePage.start, 1);
  assert.equal(review.candidatePage.end, 25);
  review.changePage(1);
  assert.equal(review.candidatePage.items.length, 23);
  assert.equal(review.candidatePage.start, 26);
  assert.equal(review.candidatePage.end, 48);
  review.showBlockedCandidates(true);
  assert.equal(review.candidatePage.page, 1);
  assert.equal(review.candidatePage.total, 72);
  review.state.page = 500;
  assert.equal(review.candidatePage.page, 3);
  assert.equal(review.candidatePage.items.length, 22);
  review.changePage(-1);
  assert.equal(review.candidatePage.page, 2);
  review.changePageSize(50);
  assert.equal(review.candidatePage.page, 1);
  assert.equal(review.candidatePage.items.length, 50);
  review.state.candidates = [];
  assert.deepEqual(review.candidatePage, {
    items: [],
    total: 0,
    page: 1,
    pageCount: 1,
    start: 0,
    end: 0,
  });
});

test('searches titles, years and review notes without discarding selections', () => {
  const review = controller([candidate(10), candidate(20, false), candidate(30)]);
  review.selectCandidate(review.state.candidates[0], true);
  review.state.page = 3;
  review.searchCandidates('  QUIET TITLE 30  ');
  assert.deepEqual(
    review.candidatePage.items.map((item) => item.item.key),
    ['title-30'],
  );
  assert.equal(review.candidatePage.page, 1);
  review.searchCandidates('1999');
  assert.equal(review.candidatePage.items[0].item.key, 'title-10');
  review.searchCandidates('FAMILY ANIMATION');
  assert.equal(review.candidatePage.total, 0);
  review.showBlockedCandidates(true);
  assert.equal(review.candidatePage.items[0].item.key, 'title-20');
  review.state.candidates[2].warnings = ['History coverage is unconfirmed'];
  review.searchCandidates('unconfirmed');
  assert.deepEqual(
    review.candidatePage.items.map((item) => item.item.key),
    ['title-30'],
  );
  assert.deepEqual([...review.state.selected], ['title-10']);
});

test('selects and deselects only eligible rows on the visible page', () => {
  const review = controller(
    Array.from({ length: 60 }, (_, index) => candidate(index, index % 3 !== 0)),
  );
  review.showBlockedCandidates(true);
  review.selectCandidatePage(true);
  const firstPageKeys = [...review.state.selected];
  assert.equal(firstPageKeys.length, 16);
  assert.ok(firstPageKeys.every((key) => Number(key.split('-')[1]) < 25));
  review.changePage(1);
  review.selectCandidatePage(true);
  assert.equal(review.state.selected.size, 33);
  review.selectCandidatePage(false);
  assert.deepEqual([...review.state.selected], firstPageKeys);
  review.selectCandidate(review.state.candidates[0], true);
  assert.ok(!review.state.selected.has('title-0'));
  review.searchCandidates('Quiet title 59');
  review.selectCandidatePage(true);
  assert.equal(review.state.selected.size, 17);
  assert.ok(review.state.selected.has('title-59'));
  review.searchCandidates('No matches');
  review.selectCandidatePage(false);
  assert.equal(review.state.selected.size, 17);
});

test('caps cross-page selections at 200 and allows deselection and replacement', () => {
  const review = controller(Array.from({ length: 250 }, (_, index) => candidate(index)));
  review.changePageSize(100);
  review.selectCandidatePage(true);
  review.changePage(1);
  review.selectCandidatePage(true);
  review.changePage(1);
  review.selectCandidatePage(true);
  review.selectCandidate(review.state.candidates[249], true);
  assert.equal(review.state.selected.size, 200);
  assert.ok(!review.state.selected.has('title-249'));
  review.selectCandidate(review.state.candidates[0], false);
  review.selectCandidatePage(true);
  assert.equal(review.state.selected.size, 200);
  assert.ok(review.state.selected.has('title-200'));
  assert.ok(!review.state.selected.has('title-201'));
  review.selectCandidatePage(false);
  assert.equal(review.state.selected.size, 199);
  assert.ok(review.state.selected.has('title-199'));
});

test('refreshes discard removed or newly ineligible selections and reset explicit previews', async (context) => {
  const review = controller([candidate(1), candidate(2), candidate(3)]);
  review.selectCandidatePage(true);
  context.mock.method(globalThis, 'fetch', async (url) =>
    Response.json(url.endsWith('/preview') ? [candidate(1), candidate(2, false)] : []),
  );
  await review.load();
  assert.deepEqual([...review.state.selected], ['title-1']);
  review.state.page = 99;
  review.searchCandidates('Quiet');
  await review.previewCleanup();
  assert.equal(review.state.selected.size, 0);
  assert.equal(review.state.page, 1);
  assert.equal(review.state.search, 'Quiet');
});

test('draft submissions contain exactly the explicit selections across pages and searches', async (context) => {
  const review = controller(Array.from({ length: 60 }, (_, index) => candidate(index)));
  review.selectCandidate(review.candidatePage.items[0], true);
  review.changePage(1);
  review.selectCandidate(review.candidatePage.items[0], true);
  review.searchCandidates('Quiet title 59');
  let submitted;
  context.mock.method(globalThis, 'fetch', async (url, options) => {
    assert.equal(url, '/api/v1/cleanup/batches');
    assert.equal(options.method, 'POST');
    submitted = JSON.parse(options.body);
    return Response.json({ id: 'reviewed-batch', status: 'draft' });
  });
  await review.createDraft();
  assert.deepEqual(submitted.itemKeys, ['title-0', 'title-25']);
  assert.equal(review.state.tab, 'batches');
  assert.equal(review.state.selected.size, 0);
  assert.equal(review.state.batches[0].id, 'reviewed-batch');
});
