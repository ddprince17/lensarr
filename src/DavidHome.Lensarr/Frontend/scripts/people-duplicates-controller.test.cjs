const assert = require('node:assert/strict');
const path = require('node:path');
const { test } = require('node:test');
const loadTypeScript = require('./load-typescript.cjs');
const { PeopleDuplicatesController } = loadTypeScript(
  path.resolve(__dirname, '../src/controllers/people-duplicates-controller.ts'),
);

const match = {
  email: 'alex@example.test',
  first: { id: 'profile-a', name: 'Alex', providers: ['plex'] },
  second: { id: 'profile-b', name: 'Alexander', providers: ['jellyfin'] },
};
const response = (data, status = 200) => ({
  ok: status < 400,
  status,
  async text() {
    return data === undefined ? '' : JSON.stringify(data);
  },
  async json() {
    return data;
  },
});
const page = { items: [match], hasMore: true, nextCursor: 'next-pair', pageSize: 12 };
function controller() {
  const workspace = {
    admin: true,
    modal: null,
    requestUpdate() {},
    addController() {},
    async openModal(name) {
      this.modal = name;
    },
  };
  let refreshed = 0;
  const duplicates = new PeopleDuplicatesController(workspace, async () => {
    refreshed++;
  });
  return { duplicates, refreshed: () => refreshed };
}

test('suggestions request a bounded page, follow its cursor and are not requested for viewers', async (context) => {
  const { duplicates } = controller();
  const requests = [];
  context.mock.method(globalThis, 'fetch', async (url) => {
    requests.push(new URL(url, 'http://local.test'));
    return response(page);
  });
  await duplicates.load();
  assert.equal(requests[0].pathname, '/api/v1/people/duplicates');
  assert.equal(requests[0].searchParams.get('pageSize'), '12');
  assert.equal(requests[0].searchParams.has('page'), false);
  assert.deepEqual(duplicates.listing.state.items, [match]);
  await duplicates.listing.navigate(1);
  assert.equal(requests[1].searchParams.get('cursor'), 'next-pair');
  duplicates.workspace.admin = false;
  await duplicates.load();
  assert.equal(requests.length, 2);
});

test('review waits for an explicit choice and combines into the chosen destination with the expected email', async (context) => {
  const { duplicates, refreshed } = controller();
  const requests = [];
  context.mock.method(globalThis, 'fetch', async (url, options) => {
    requests.push({ url, ...options });
    return response(options.method === 'GET' ? page : undefined);
  });
  await duplicates.review(match);
  assert.equal(duplicates.workspace.modal, 'personDuplicate');
  assert.equal(requests.length, 0);
  duplicates.state.keepId = match.first.id;
  await duplicates.combine();
  assert.equal(requests[0].url, '/api/v1/people/profile-b/merge');
  assert.equal(requests[0].method, 'POST');
  assert.deepEqual(JSON.parse(requests[0].body), {
    targetPersonId: match.first.id,
    matchingEmail: match.email,
  });
  assert.equal(refreshed(), 1);
  assert.equal(duplicates.workspace.modal, null);
  assert.equal(duplicates.state.review, null);
  assert.equal(duplicates.listing.state.page, 1);
});

test('a stale shared email keeps the review and selected destination available for recovery', async (context) => {
  const { duplicates, refreshed } = controller();
  context.mock.method(globalThis, 'fetch', async () =>
    response(
      { error: 'The shared email changed. Refresh the matches and review them again.' },
      409,
    ),
  );
  await duplicates.review(match);
  duplicates.state.keepId = match.first.id;
  await assert.rejects(() => duplicates.combine(), /shared email changed/);
  assert.equal(duplicates.workspace.modal, 'personDuplicate');
  assert.equal(duplicates.state.review, match);
  assert.equal(duplicates.state.keepId, match.first.id);
  assert.equal(refreshed(), 0);
});

test('keeping a pair separate records the reviewed email without changing profiles', async (context) => {
  const { duplicates, refreshed } = controller();
  const requests = [];
  context.mock.method(globalThis, 'fetch', async (url, options) => {
    requests.push({ url, ...options });
    return response(
      options.method === 'GET'
        ? { ...page, items: [], hasMore: false, nextCursor: null }
        : undefined,
    );
  });
  await duplicates.review(match);
  await duplicates.keepSeparate(match);
  assert.equal(requests[0].url, '/api/v1/people/duplicates/profile-a/keep-separate');
  assert.deepEqual(JSON.parse(requests[0].body), {
    targetPersonId: match.second.id,
    email: match.email,
  });
  assert.equal(refreshed(), 0);
  assert.equal(duplicates.workspace.modal, null);
  assert.deepEqual(duplicates.listing.state.items, []);
});

test('unavailable suggestions expose the shared retry state and can be loaded again', async (context) => {
  const { duplicates } = controller();
  let failed = true;
  context.mock.method(globalThis, 'fetch', async () =>
    failed ? response({ error: 'Matches temporarily unavailable.' }, 503) : response(page),
  );
  await duplicates.load();
  assert.equal(duplicates.listing.state.error, 'Matches temporarily unavailable.');
  failed = false;
  await duplicates.load();
  assert.equal(duplicates.listing.state.error, '');
  assert.deepEqual(duplicates.listing.state.items, [match]);
});

for (const exact of [true, false]) {
  test(`${exact ? 'exact' : 'similar'} usernames require confirmation and send their evidence when combining or dismissing`, async (context) => {
    const username = { first: 'ddprince', second: exact ? 'ddprince' : 'ddprinc', exact };
    const suggestion = { ...match, email: null, username };
    const { duplicates, refreshed } = controller();
    const requests = [];
    context.mock.method(globalThis, 'fetch', async (url, options) => {
      requests.push({ url, ...options });
      return response(options.method === 'GET' ? { ...page, items: [] } : undefined);
    });
    await duplicates.review(suggestion);
    assert.equal(requests.length, 0);
    duplicates.state.keepId = suggestion.first.id;
    await duplicates.combine();
    assert.deepEqual(JSON.parse(requests[0].body), {
      targetPersonId: suggestion.first.id,
      matchingUsername: username,
    });
    assert.equal(refreshed(), 1);
    requests.length = 0;
    await duplicates.review(suggestion);
    await duplicates.keepSeparate(suggestion);
    assert.deepEqual(JSON.parse(requests[0].body), {
      targetPersonId: suggestion.second.id,
      username,
    });
    assert.equal(refreshed(), 1);
    assert.equal(duplicates.state.review, null);
    assert.equal(duplicates.workspace.modal, null);
  });
}

test('explicit opening loads suggestions and closing cancels without accepting a late result', async (context) => {
  const { duplicates } = controller();
  const requests = [];
  context.mock.method(
    globalThis,
    'fetch',
    (url, options) => new Promise((resolve) => requests.push({ resolve, signal: options.signal })),
  );
  assert.equal(requests.length, 0);
  const old = duplicates.setOpen(true);
  assert.equal(duplicates.state.open, true);
  assert.equal(duplicates.listing.state.loading, true);
  await duplicates.setOpen(false);
  assert.equal(requests[0].signal.aborted, true);
  assert.equal(duplicates.state.checked, false);
  const current = duplicates.setOpen(true);
  requests[1].resolve(response(page));
  await current;
  requests[0].resolve(response({ ...page, items: [] }));
  await old;
  assert.deepEqual(duplicates.listing.state.items, [match]);
  assert.equal(duplicates.state.checked, true);
  assert.equal(duplicates.state.open, true);
});

test('failed explicit checks stay unknown and reopening retries rather than showing a false zero', async (context) => {
  const { duplicates } = controller();
  let failed = true;
  context.mock.method(globalThis, 'fetch', async () =>
    failed ? response({ error: 'Unavailable' }, 503) : response({ ...page, items: [] }),
  );
  await duplicates.setOpen(true);
  assert.equal(duplicates.state.checked, false);
  assert.equal(duplicates.listing.state.error, 'Unavailable');
  await duplicates.setOpen(false);
  failed = false;
  await duplicates.setOpen(true);
  assert.equal(duplicates.state.checked, true);
  assert.equal(duplicates.listing.state.error, '');
  assert.deepEqual(duplicates.listing.state.items, []);
});
