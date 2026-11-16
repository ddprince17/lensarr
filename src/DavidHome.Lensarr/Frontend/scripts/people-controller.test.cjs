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

test('bulk selection persists across pages and retains choices after a failed request', async (context) => {
  const people = controller();
  people.listing.state.items = [{ id: 'one', name: 'One' }];
  people.selectPage(true);
  people.listing.state.items = [{ id: 'two', name: 'Two' }];
  people.selectPage(true);
  await people.openBulk();
  people.bulkNotices = 'false';
  let sent;
  context.mock.method(globalThis, 'fetch', async (_url, options) => {
    sent = JSON.parse(options.body);
    return response({ error: 'Try again' }, false);
  });
  await assert.rejects(people.applyBulk());
  assert.deepEqual(sent, {
    ids: ['one', 'two'],
    accessAction: null,
    reportEnabled: false,
  });
  assert.equal(people.selected.size, 2);
  assert.equal(people.bulkNotices, 'false');
  assert.equal(people.workspace.modal, 'peopleBulk');
});

test('bulk choices reset on open, send independent fields and report server counts', async (context) => {
  const people = controller();
  people.selectPerson({ id: 'one', name: 'One' }, true);
  people.bulkAccess = 'useSyncedAccess';
  people.bulkNotices = 'false';
  await people.openBulk();
  assert.equal(people.bulkAccess, '');
  assert.equal(people.bulkNotices, '');
  const payloads = [],
    notices = [];
  people.workspace.notify = (message) => notices.push(message);
  context.mock.method(globalThis, 'fetch', async (url, options) => {
    if (options.method === 'PATCH') {
      payloads.push(JSON.parse(options.body));
      return response({ changed: 0, unchanged: 1 });
    }
    return response(result('one', false));
  });
  people.bulkAccess = 'noLibraries';
  await people.applyBulk();
  assert.deepEqual(payloads[0], {
    ids: ['one'],
    accessAction: 'noLibraries',
    reportEnabled: null,
  });
  assert.deepEqual(notices, ['0 changed, 1 unchanged.']);
  assert.equal(people.selected.size, 1);
  people.clearSelection();
  assert.equal(people.selected.size, 0);
});

test('loading People never requests optional duplicate matching', async (context) => {
  const people = controller();
  people.workspace.admin = true;
  const paths = [];
  context.mock.method(globalThis, 'fetch', async (url) => {
    paths.push(new URL(url, 'http://local.test').pathname);
    return response(result('one', false));
  });
  await people.load();
  assert.deepEqual(paths, ['/api/v1/people/browse']);
  assert.equal(people.duplicates.state.checked, false);
  assert.equal(people.duplicates.state.open, false);
});

test('access draft preserves manual selections and sends revision only after explicit edits', async (context) => {
  const people = controller();
  const calls = [];
  people.workspace.loadPage = async () => {};
  context.mock.method(globalThis, 'fetch', async (url, options) => {
    calls.push({ url, options });
    if (options.method === 'PUT') return response({});
    if (url.includes('/library-access'))
      return response({
        revision: 'rev1',
        mode: 'manual',
        status: 'unknown',
        libraryIds: ['plex:1'],
        legacyAllLibraries: false,
        reviewRequired: true,
        libraries: [
          {
            id: 'plex:1',
            name: 'Movies',
            connectionId: 'plex',
            connectionName: 'Home',
            provider: 'plex',
            selectable: true,
            disabledReason: null,
          },
        ],
        sources: [],
      });
    return response({ items: [], hasMore: false, nextCursor: null, pageSize: 12 });
  });
  const person = {
    id: 'p',
    name: 'Viewer',
    allowedLibraryIds: ['old'],
    libraryAccessConfirmed: true,
    reportEnabled: false,
  };
  await people.managePerson(person);
  assert.equal(people.selectedLibraryIds.has('plex:1'), true);
  await people.saveProfile(person);
  let payload = JSON.parse(calls.find((call) => call.options.method === 'PUT').options.body);
  assert.equal('libraryAccess' in payload, false);
  assert.equal('allowedLibraryIds' in payload, false);
  people.accessDirty = true;
  people.accessMode = 'manual';
  people.selectedLibraryIds.clear();
  await people.saveProfile(person);
  payload = JSON.parse(calls.filter((call) => call.options.method === 'PUT').at(-1).options.body);
  assert.deepEqual(payload.libraryAccess, { mode: 'manual', libraryIds: [], revision: 'rev1' });
});

test('late access responses cannot replace the newly opened person draft', async (context) => {
  const people = controller();
  const requests = [];
  context.mock.method(globalThis, 'fetch', (url) => {
    if (url.includes('/library-access'))
      return new Promise((resolve) => requests.push({ url, resolve }));
    return Promise.resolve(response({ items: [], hasMore: false, nextCursor: null, pageSize: 12 }));
  });
  const first = people.managePerson({ id: 'first', name: 'First' });
  await flush();
  const second = people.managePerson({ id: 'second', name: 'Second' });
  await flush();
  const access = (revision) => ({
    revision,
    mode: 'automatic',
    status: 'unknown',
    libraryIds: [],
    libraries: [],
    sources: [],
    legacyAllLibraries: false,
    reviewRequired: false,
    selectionEditable: true,
    selectedCount: 0,
  });
  requests[1].resolve(response(access('new')));
  await second;
  requests[0].resolve(response(access('old')));
  await first;
  assert.equal(people.access.revision, 'new');
  assert.equal(people.state.formPerson.id, 'second');
  assert.equal(people.accessLoading, false);
});

test('a failed access save retains the manual draft and open profile', async (context) => {
  const people = controller();
  people.workspace.modal = 'person';
  people.access = {
    revision: 'old',
    mode: 'manual',
    status: 'unknown',
    libraryIds: [],
    libraries: [],
    sources: [],
    legacyAllLibraries: false,
    reviewRequired: false,
    selectionEditable: true,
    selectedCount: 0,
  };
  people.accessDirty = true;
  people.accessMode = 'manual';
  people.selectedLibraryIds.add('server:library');
  context.mock.method(globalThis, 'fetch', async () =>
    response({ error: 'Access changed' }, false),
  );
  await assert.rejects(
    people.saveProfile({
      id: 'p',
      name: 'Edited',
      allowedLibraryIds: [],
      libraryAccessConfirmed: false,
    }),
  );
  assert.equal(people.workspace.modal, 'person');
  assert.equal(people.accessDirty, true);
  assert.deepEqual([...people.selectedLibraryIds], ['server:library']);
});

test('failed access read can retry without discarding independent profile edits', async (context) => {
  const people = controller();
  let attempts = 0;
  context.mock.method(globalThis, 'fetch', async (url, options) => {
    if (url.includes('/library-access')) {
      if (++attempts === 1)
        return response({ error: 'Synthetic permission read unavailable.' }, false);
      return response({
        revision: 'retry-revision',
        mode: 'automatic',
        status: 'unknown',
        libraryIds: [],
        libraries: [],
        sources: [],
        reviewRequired: false,
        legacyAllLibraries: false,
        selectionEditable: true,
        selectedCount: 0,
      });
    }
    return response({ items: [], hasMore: false, nextCursor: null, pageSize: 50 });
  });
  await people.managePerson({
    id: 'person',
    name: 'Original',
    email: 'original@example.test',
    reportEnabled: true,
  });
  assert.match(people.accessError, /Synthetic permission read unavailable/);
  people.state.formPerson.name = 'Edited name';
  people.state.formPerson.email = 'edited@example.test';
  people.state.formPerson.reportEnabled = false;
  await people.retryLibraryAccess();
  assert.equal(people.accessError, '');
  assert.equal(people.access.revision, 'retry-revision');
  assert.equal(people.state.formPerson.name, 'Edited name');
  assert.equal(people.state.formPerson.email, 'edited@example.test');
  assert.equal(people.state.formPerson.reportEnabled, false);
});

test('failed access read permits unchanged-access save but cannot submit a changed access draft', async (context) => {
  const people = controller();
  people.workspace.loadPage = async () => {};
  const puts = [];
  context.mock.method(globalThis, 'fetch', async (url, options) => {
    if (options.method === 'PUT') {
      puts.push(JSON.parse(options.body));
      return response({});
    }
    if (url.includes('/library-access'))
      return response({ error: 'Synthetic permission read unavailable.' }, false);
    return response({ items: [], hasMore: false, nextCursor: null, pageSize: 50 });
  });
  await people.managePerson({
    id: 'person',
    name: 'Viewer',
    reportEnabled: true,
    allowedLibraryIds: ['existing'],
    libraryAccessConfirmed: true,
  });
  people.state.formPerson.reportEnabled = false;
  await people.saveProfile(people.state.formPerson);
  assert.equal(puts.length, 1);
  assert.equal(puts[0].reportEnabled, false);
  assert.equal('libraryAccess' in puts[0], false);
  assert.equal('allowedLibraryIds' in puts[0], false);
  assert.equal('libraryAccessConfirmed' in puts[0], false);
  people.accessDirty = true;
  await assert.rejects(
    people.saveProfile(people.state.formPerson),
    /Reload and review library access/,
  );
  assert.equal(puts.length, 1);
});
