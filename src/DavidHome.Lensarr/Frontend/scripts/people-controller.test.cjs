const assert = require('node:assert/strict');
const path = require('node:path');
const { test } = require('node:test');
const loadTypeScript = require('./load-typescript.cjs');
const { PeopleController } = loadTypeScript(
  path.resolve(__dirname, '../src/controllers/people-controller.ts'),
);

const response = (data, ok = true) => ({
  ok,
  status: ok ? 200 : 503,
  async text() {
    return JSON.stringify(data);
  },
  async json() {
    return data;
  },
});
const result = (id, more = true) => ({
  items: [{ id }],
  hasMore: more,
  nextCursor: more ? `after-${id}` : null,
  pageSize: 24,
  platforms: ['plex', 'jellyfin'],
});
const flush = () => new Promise((resolve) => setImmediate(resolve));
function controller() {
  const workspace = {
    days: '30',
    modal: null,
    requestUpdate() {},
    addController() {},
    async openModal(name) {
      this.modal = name;
    },
  };
  return new PeopleController(workspace);
}

test('browsing sends filters and period while receiving only one server-selected page', async (context) => {
  const people = controller();
  people.state.people = [{ id: 'directory-only' }];
  people.state.search = 'a+b@example.test';
  people.state.platform = 'jellyfin';
  context.mock.method(globalThis, 'fetch', async (url) => {
    const query = new URL(url, 'http://local.test').searchParams;
    assert.equal(query.get('search'), 'a+b@example.test');
    assert.equal(query.get('platform'), 'jellyfin');
    assert.equal(query.get('days'), '30');
    assert.equal(query.has('page'), false);
    assert.equal(query.has('cursor'), false);
    assert.equal(query.get('sort'), 'hours');
    return response(result('page-person'));
  });
  await people.loadResults();
  assert.equal(people.listing.state.page, 1);
  assert.deepEqual(people.state.results, [{ id: 'page-person' }]);
  assert.deepEqual(people.state.people, [{ id: 'directory-only' }]);
});

test('late directory responses cannot replace a newer search even when transport ignores cancellation', async (context) => {
  const people = controller();
  const requests = [];
  context.mock.method(
    globalThis,
    'fetch',
    (url, options) => new Promise((resolve) => requests.push({ resolve, signal: options.signal })),
  );
  const old = people.loadResults();
  people.state.search = 'new';
  const current = people.loadResults();
  assert.equal(requests[0].signal.aborted, true);
  requests[1].resolve(response(result('new')));
  await current;
  requests[0].resolve(response(result('old')));
  await old;
  assert.equal(people.state.results[0].id, 'new');
  assert.equal(people.listing.state.loading, false);
});

test('search is debounced and filter and page-size changes reset paging', async (context) => {
  context.mock.timers.enable({ apis: ['setTimeout'] });
  const people = controller();
  const requests = [];
  context.mock.method(globalThis, 'fetch', async (url) => {
    requests.push(url);
    return response(result('match'));
  });
  people.searchPeople('a');
  people.searchPeople('alex');
  context.mock.timers.tick(249);
  assert.equal(requests.length, 0);
  context.mock.timers.tick(1);
  await flush();
  assert.equal(requests.length, 1);
  assert.equal(people.listing.state.page, 1);
  assert.equal(new URL(requests[0], 'http://local.test').searchParams.get('search'), 'alex');
  people.filterPeople('pageSize', '24');
  await flush();
  assert.equal(people.listing.state.page, 1);
  assert.equal(new URL(requests.at(-1), 'http://local.test').searchParams.get('pageSize'), '24');
  people.listing.state.page = 2;
  people.filterPeople('activity', 'inactive');
  await flush();
  assert.equal(people.listing.state.page, 1);
  people.clearFilters();
  await flush();
  assert.equal(people.state.search, '');
  assert.equal(people.state.activity, 'all');
  people.hostDisconnected();
});

test('a failed browse can be retried without discarding filters', async (context) => {
  const people = controller();
  people.state.platform = 'plex';
  let failed = true;
  context.mock.method(globalThis, 'fetch', async () =>
    failed ? response({ error: 'Directory unavailable.' }, false) : response(result('restored')),
  );
  await people.loadResults();
  assert.equal(people.listing.state.error, 'Directory unavailable.');
  assert.equal(people.listing.state.loading, false);
  failed = false;
  await people.loadResults();
  assert.equal(people.listing.state.error, '');
  assert.equal(people.state.platform, 'plex');
});

test('activity opens before its request completes and can be cancelled without late updates', async (context) => {
  const people = controller();
  let complete;
  let signal;
  context.mock.method(globalThis, 'fetch', (url, options) => {
    signal = options.signal;
    return new Promise((resolve) => {
      complete = resolve;
    });
  });
  const pending = people.showActivity({ id: 'person-1', name: 'One' });
  await flush();
  assert.equal(people.workspace.modal, 'personActivity');
  assert.equal(people.state.activityLoading, true);
  people.workspace.modal = null;
  people.cancelActivity();
  assert.equal(signal.aborted, true);
  complete(response({ person: { id: 'person-1' }, activity: { page: 1 } }));
  await pending;
  assert.equal(people.state.activityReport, null);
  assert.equal(people.state.activityLoading, false);
});

test('activity failures remain retryable and history defaults to all recorded watches', async (context) => {
  const people = controller();
  const urls = [];
  let failed = true;
  context.mock.method(globalThis, 'fetch', async (url) => {
    urls.push(url);
    return failed
      ? response({ error: 'History unavailable.' }, false)
      : response({ person: { id: 'person-1' }, activity: result('watch-1') });
  });
  await people.showActivity({ id: 'person-1' });
  assert.equal(people.state.activityError, 'History unavailable.');
  failed = false;
  await people.loadActivity();
  assert.equal(people.state.activityError, '');
  await people.activityListing.navigate(1);
  assert.equal(people.activityListing.state.page, 2);
  const url = new URL(urls.at(-1), 'http://local.test');
  assert.equal(url.pathname, '/api/v1/people/person-1/activity');
  assert.equal(url.searchParams.has('days'), false);
  assert.equal(url.searchParams.get('cursor'), 'after-watch-1');
  people.hostDisconnected();
});

test('activity periods reset paging independently of the directory and new people open all history', async (context) => {
  const people = controller();
  const urls = [];
  context.mock.method(globalThis, 'fetch', async (url) => {
    urls.push(new URL(url, 'http://local.test'));
    return response({ person: { id: 'person-1' }, activity: result('watch-1') });
  });

  await people.showActivity({ id: 'person-1' });
  assert.equal(people.state.activityDays, '');
  assert.equal(urls.at(-1).searchParams.has('days'), false);
  await people.activityListing.navigate(1);
  assert.equal(people.activityListing.state.page, 2);

  people.changeActivityPeriod('90');
  await flush();
  assert.equal(people.activityListing.state.page, 1);
  assert.equal(urls.at(-1).searchParams.get('days'), '90');
  assert.equal(urls.at(-1).searchParams.has('cursor'), false);
  assert.equal(people.workspace.days, '30');
  await people.activityListing.navigate(1);
  assert.equal(urls.at(-1).searchParams.get('days'), '90');
  assert.equal(urls.at(-1).searchParams.get('cursor'), 'after-watch-1');
  await people.activityListing.resize(48);
  assert.equal(urls.at(-1).searchParams.get('days'), '90');
  assert.equal(urls.at(-1).searchParams.get('pageSize'), '48');
  assert.equal(urls.at(-1).searchParams.has('cursor'), false);

  people.changeActivityPeriod('');
  await flush();
  assert.equal(urls.at(-1).searchParams.has('days'), false);
  assert.equal(people.activityListing.state.page, 1);
  people.changeActivityPeriod('365');
  await flush();
  await people.showActivity({ id: 'person-2' });
  assert.equal(people.state.activityDays, '');
  assert.equal(urls.at(-1).pathname, '/api/v1/people/person-2/activity');
  assert.equal(urls.at(-1).searchParams.has('days'), false);
  assert.equal(urls.at(-1).searchParams.has('cursor'), false);
  people.hostDisconnected();
});

test('a superseded activity period cannot replace history or clear the current loading state', async (context) => {
  const people = controller();
  const requests = [];
  context.mock.method(
    globalThis,
    'fetch',
    (url, options) => new Promise((resolve) => requests.push({ resolve, signal: options.signal })),
  );
  const first = people.showActivity({ id: 'person-1' });
  await flush();
  people.changeActivityPeriod('90');
  assert.equal(requests[0].signal.aborted, true);
  requests[0].resolve(response({ person: { id: 'person-1' }, activity: result('old') }));
  await first;
  assert.equal(people.state.activityLoading, true);
  assert.equal(people.state.activityReport, null);

  requests[1].resolve(response({ person: { id: 'person-1' }, activity: result('current') }));
  await flush();
  assert.equal(people.state.activityReport.activity.items[0].id, 'current');
  assert.equal(people.state.activityDays, '90');
  assert.equal(people.state.activityLoading, false);
  people.hostDisconnected();
});
