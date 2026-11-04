const assert = require('node:assert/strict');
const path = require('node:path');
const { test } = require('node:test');
const load = require('./load-typescript.cjs');
const { MediaRequestersController } = load(
  path.resolve(__dirname, '../src/controllers/media-requesters-controller.ts'),
);
const { requestContext } = load(path.resolve(__dirname, '../src/templates/request-context.ts'));
const host = () => ({ addController() {}, requestUpdate() {}, days: '30' });
const report = (id, more = false) => ({
  titleKey: id,
  kind: 'series',
  hasProviderIds: true,
  sources: [{ connectionId: 's', name: 'Seerr', state: 'current' }],
  requests: {
    items: [{ id }],
    hasMore: more,
    nextCursor: more ? 'second-page' : null,
    pageSize: 12,
  },
});
const response = (value) => ({ ok: true, status: 200, text: async () => JSON.stringify(value) });

test('request attribution uses the canonical encoded root and all retained dates with bounded pages', async (t) => {
  const urls = [];
  t.mock.method(globalThis, 'fetch', async (url) => {
    urls.push(new URL(url, 'http://local.test'));
    return response(report(urls.length === 1 ? 'first' : 'second', urls.length === 1));
  });
  const controller = new MediaRequestersController(host(), 'root/key');
  await controller.load();
  assert.equal(urls[0].pathname, '/api/v1/library/root%2Fkey/requesters');
  assert.equal(urls[0].searchParams.get('pageSize'), '12');
  assert.equal(urls[0].searchParams.has('days'), false);
  assert.equal(controller.report.titleKey, 'first');
  await controller.navigate(1);
  assert.equal(urls[1].searchParams.get('cursor'), 'second-page');
  assert.deepEqual(controller.state.items, [{ id: 'second' }]);
});

test('failed reads keep existing evidence and can retry without changing cleanup or modal state', async (t) => {
  let calls = 0;
  t.mock.method(globalThis, 'fetch', async () => {
    if (++calls === 2) throw new Error('Attribution unavailable');
    return response(report('retained', true));
  });
  const controller = new MediaRequestersController(host(), 'root');
  await controller.load();
  await controller.navigate(1);
  assert.equal(controller.state.error, 'Attribution unavailable');
  assert.deepEqual(controller.state.items, [{ id: 'retained' }]);
  assert.equal(controller.state.page, 1);
  await controller.load();
  assert.equal(controller.state.error, '');
  assert.equal(controller.state.page, 2);
});

test('closing or changing a title cancels reads and discards late responses including source health', async (t) => {
  const pending = [];
  t.mock.method(
    globalThis,
    'fetch',
    (_url, options) => new Promise((resolve) => pending.push({ resolve, signal: options.signal })),
  );
  const controller = new MediaRequestersController(host(), 'root');
  const first = controller.load();
  controller.cancel();
  pending[0].resolve(response(report('obsolete')));
  await first;
  assert.equal(pending[0].signal.aborted, true);
  assert.equal(controller.report, undefined);
  assert.deepEqual(controller.state.items, []);
  assert.equal(controller.state.loading, false);
});

test('request scope distinguishes movies, explicit seasons, specials and unknown TV scope', () => {
  assert.equal(requestContext('movie', []), 'Movie request');
  assert.equal(requestContext('series', [2]), 'Season 2 requested');
  assert.equal(requestContext('series', [0, 1, 3]), 'Seasons 0 (specials), 1, 3 requested');
  assert.equal(requestContext('series', []), 'Series request · Season scope unavailable');
  assert.doesNotMatch(requestContext('series', []), /entire|episode/i);
});
