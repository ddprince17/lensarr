const assert = require('node:assert/strict');
const path = require('node:path');
const { test } = require('node:test');
const loadTypeScript = require('./load-typescript.cjs');
const { PagedListing } = loadTypeScript(
  path.resolve(__dirname, '../src/controllers/paged-listing.ts'),
);
const host = () => ({ addController() {}, requestUpdate() {} });
const page = (name, nextCursor = null) => ({
  items: [name],
  hasMore: Boolean(nextCursor),
  nextCursor,
  pageSize: 24,
});

test('next and previous use opaque boundaries without requesting counts or offsets', async () => {
  const queries = [];
  const listing = new PagedListing(host(), async (q) => {
    queries.push(q);
    return q.has('cursor') ? page('second') : page('first', 'opaque-boundary');
  });
  await listing.load(new URLSearchParams({ sort: 'name', days: '30' }));
  await listing.navigate(1);
  assert.equal(listing.state.page, 2);
  assert.deepEqual(listing.state.items, ['second']);
  assert.equal(queries[1].get('cursor'), 'opaque-boundary');
  assert.equal(queries[1].get('days'), '30');
  await listing.navigate(-1);
  assert.equal(listing.state.page, 1);
  assert.equal(queries.at(-1).has('cursor'), false);
  assert.ok(queries.every((q) => !q.has('offset') && !q.has('page') && !q.has('count')));
});

test('failed next page retains the current page and retry requests the failed boundary', async () => {
  let fail = true;
  const queries = [];
  const listing = new PagedListing(host(), async (q) => {
    queries.push(q);
    if (q.has('cursor') && fail) throw new Error('Temporary failure');
    return q.has('cursor') ? page('second') : page('first', 'next');
  });
  await listing.load();
  await listing.navigate(1);
  assert.equal(listing.state.page, 1);
  assert.deepEqual(listing.state.items, ['first']);
  assert.equal(listing.state.error, 'Temporary failure');
  fail = false;
  await listing.load();
  assert.equal(queries.at(-1).get('cursor'), 'next');
  assert.equal(listing.state.page, 2);
});

test('new filters cancel previous requests and discard stale results even when transport ignores abort', async () => {
  const requests = [];
  const listing = new PagedListing(
    host(),
    (q, signal) => new Promise((resolve) => requests.push({ resolve, signal })),
  );
  const old = listing.load(new URLSearchParams({ search: 'old' }));
  const current = listing.load(new URLSearchParams({ search: 'new' }));
  assert.equal(requests[0].signal.aborted, true);
  requests[1].resolve(page('new'));
  await current;
  requests[0].resolve(page('old'));
  await old;
  assert.deepEqual(listing.state.items, ['new']);
  assert.equal(listing.state.loading, false);
});

test('page-size and reporting-period changes restart navigation and hide stale rows if the new query fails', async () => {
  const queries = [];
  let fail = false;
  const listing = new PagedListing(host(), async (q) => {
    queries.push(q);
    if (fail) throw new Error('Offline');
    return page('row', 'next');
  });
  await listing.load(new URLSearchParams({ days: '30' }));
  await listing.navigate(1);
  await listing.resize(48);
  assert.equal(listing.state.page, 1);
  assert.equal(queries.at(-1).has('cursor'), false);
  assert.equal(queries.at(-1).get('pageSize'), '48');
  fail = true;
  await listing.load(new URLSearchParams({ days: '90' }));
  assert.equal(listing.state.page, 1);
  assert.deepEqual(listing.state.items, []);
  assert.equal(listing.state.error, 'Offline');
});
