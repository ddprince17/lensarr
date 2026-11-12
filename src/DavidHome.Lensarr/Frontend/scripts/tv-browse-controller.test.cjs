const assert = require('node:assert/strict');
const path = require('node:path');
const { test } = require('node:test');
const loadTypeScript = require('./load-typescript.cjs');
const { TvBrowseController } = loadTypeScript(
  path.resolve(__dirname, '../src/controllers/tv-browse-controller.ts'),
);
const host = () => ({ addController() {}, requestUpdate() {} });
const result = (items, nextCursor = null, revision = 'v1') => ({
  items,
  hasMore: !!nextCursor,
  nextCursor,
  pageSize: 24,
  totalCount: 1000,
  revision,
});

test('flat browsing passes 200 items with one bounded request per page and no parent fanout', async (context) => {
  const requests = [];
  context.mock.method(globalThis, 'fetch', async (url) => {
    const query = new URL(url, 'http://test.local');
    requests.push(query);
    const start = Number((query.searchParams.get('cursor') || 'page-0').split('-')[1]);
    const size = Number(query.searchParams.get('pageSize'));
    return Response.json(
      result(
        Array.from({ length: size }, (_, i) => ({ key: 'row-' + (start + i) })),
        'page-' + (start + size),
      ),
    );
  });
  const browser = new TvBrowseController(host(), () => ({ days: '30' }));
  await browser.view('episodes');
  for (let page = 1; page < 10; page++) await browser.listing.navigate(1);
  assert.equal(browser.listing.state.page, 10);
  assert.equal(browser.listing.state.items[0].key, 'row-216');
  assert.equal(browser.listing.state.items.length, 24);
  assert.equal(requests.length, 10);
  assert.ok(
    requests.every(
      (request) =>
        request.pathname.endsWith('/tv/discover') &&
        request.searchParams.get('view') === 'episodes',
    ),
  );
  assert.ok(
    requests.every(
      (request) =>
        request.searchParams.get('days') === '30' && !request.searchParams.has('titleKey'),
    ),
  );
  assert.equal(browser.state.totalCount, 1000);
});

test('root children keep Specials and unknown distinct and policy browse does not certify', async (context) => {
  const requests = [];
  context.mock.method(globalThis, 'fetch', async (url, options) => {
    requests.push({ url: new URL(url, 'http://test.local'), options });
    return Response.json(result([]));
  });
  let season = 0;
  const browser = new TvBrowseController(
    host(),
    () => ({ titleKey: 'root', season, days: '30', policy: { inactiveDays: 365 } }),
    12,
  );
  await browser.load();
  season = null;
  await browser.load();
  assert.equal(requests[0].url.searchParams.get('season'), '0');
  assert.equal(requests[1].url.searchParams.get('season'), 'unknown');
  assert.ok(
    requests.every(
      (request) =>
        request.url.searchParams.get('pageSize') === '12' && !request.url.searchParams.has('days'),
    ),
  );
  assert.ok(
    requests.every(
      (request) =>
        request.url.pathname.endsWith('/tv/discover/preview') && request.options.method === 'POST',
    ),
  );
  assert.equal(
    requests.some((request) => request.url.pathname.includes('/scopes/')),
    false,
  );
});

test('obsolete browse replies cannot replace the current rows or revision', async (context) => {
  let resolve;
  context.mock.method(globalThis, 'fetch', async (url) => {
    const request = new URL(url, 'http://test.local');
    if (!request.searchParams.get('search'))
      return new Promise((done) => {
        resolve = done;
      });
    return Response.json(result([{ key: 'current' }], null, 'new'));
  });
  const browser = new TvBrowseController(host(), () => ({}));
  const old = browser.load();
  browser.state.search = 'current';
  await browser.load();
  resolve(Response.json(result([{ key: 'obsolete' }], null, 'old')));
  await old;
  assert.equal(browser.listing.state.items[0].key, 'current');
  assert.equal(browser.state.revision, 'new');
});

test('revision failure exposes Reload list and reload drops the invalid cursor', async (context) => {
  const requests = [];
  let changed = true;
  context.mock.method(globalThis, 'fetch', async (url) => {
    const request = new URL(url, 'http://test.local');
    requests.push(request);
    return changed
      ? Response.json({ error: 'Revision changed.' }, { status: 409 })
      : Response.json(result([{ key: 'fresh' }], null, 'fresh'));
  });
  const browser = new TvBrowseController(host(), () => ({}));
  await browser.load();
  assert.equal(browser.state.changed, true);
  assert.match(browser.listing.state.error, /Reload this list/);
  changed = false;
  await browser.reload();
  assert.equal(browser.state.changed, false);
  assert.equal(browser.state.revision, 'fresh');
  assert.equal(requests.at(-1).searchParams.has('cursor'), false);
});
