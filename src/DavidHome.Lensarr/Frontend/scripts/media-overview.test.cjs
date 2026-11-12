const assert = require('node:assert/strict');
const path = require('node:path');
const { test } = require('node:test');
const load = require('./load-typescript.cjs');
const { MediaController } = load(path.resolve(__dirname, '../src/controllers/media-controller.ts'));
const { mediaDiscoveryTree } = load(
  path.resolve(__dirname, '../src/utils/media-discovery-tree.ts'),
);
const { mediaArtworkSources } = load(path.resolve(__dirname, '../src/utils/media-artwork.ts'));
const { cleanupPolicyBlock } = load(
  path.resolve(__dirname, '../src/utils/cleanup-policy-block.ts'),
);
const root = { key: 'root', title: 'Harbor', kind: 'series', recordedPlays: 999 };
const hit = (key = 'root~tv~1:1') => ({
  key,
  rootKey: 'root',
  kind: 'episode',
  title: 'Crossing',
  displayTitle: 'Harbor — S01E01 Crossing',
  root,
  item: { key, recordedPlays: 1 },
  seasonNumber: 1,
  episodeNumber: 1,
  path: [
    { key: 'root', rootKey: 'root', kind: 'series', title: 'Harbor' },
    { key: 'root~tv~1', rootKey: 'root', kind: 'season', title: 'Season 1', seasonNumber: 1 },
  ],
  artwork: { candidates: [], hasDistinctOwn: false },
});
const envelope = (row) => ({
  scope: { ...row, title: row.displayTitle },
  item: row.item,
  parents: row.path,
  artwork: row.artwork,
  capabilities: {
    viewers: true,
    history: true,
    files: true,
    relatedRequests: true,
    keep: false,
    preserve: false,
  },
});
const setup = () => {
  const workspace = {
    days: '30',
    admin: true,
    modal: null,
    addController() {},
    requestUpdate() {},
    async openModal(modal) {
      this.modal = modal;
    },
  };
  return { workspace, controller: new MediaController(workspace, {}) };
};
test('opening a child requests only its exact overview and never substitutes root metrics or mutations', async (ctx) => {
  const requests = [];
  const row = hit();
  ctx.mock.method(globalThis, 'fetch', async (url) => {
    requests.push(url);
    return Response.json(envelope(row));
  });
  const { controller } = setup();
  await controller.showMedia(root, row);
  assert.equal(requests.length, 1);
  assert.match(requests[0], /root\/scopes\/root~tv~1%3A1\/overview\?days=30$/);
  assert.deepEqual(controller.state.detailMedia, { title: row.displayTitle });
  assert.equal(controller.state.overview.item.recordedPlays, 1);
  assert.equal(controller.state.overview.capabilities.preserve, false);
  assert.equal(controller.state.watchers.length, 0);
});
test('a bad or missing scoped overview leaves an actionable error without root summary fallback', async (ctx) => {
  ctx.mock.method(globalThis, 'fetch', async () =>
    Response.json({ ...envelope(hit()), item: root }),
  );
  const { controller } = setup();
  await controller.showMedia(root, hit());
  assert.equal(controller.state.overview, null);
  assert.match(controller.state.overviewError, /no longer matches/);
  assert.equal(controller.state.detailScope.kind, 'episode');
  assert.deepEqual(controller.state.detailMedia, { title: hit().displayTitle });
});
test('late child replies and viewer pages cannot replace a newly opened parent', async (ctx) => {
  let reply, oldSignal;
  ctx.mock.method(globalThis, 'fetch', async (url, options) => {
    if (url.includes('root~tv~')) {
      oldSignal = options.signal;
      return new Promise((done) => {
        reply = done;
      });
    }
    return Response.json({
      ...envelope(hit('root')),
      scope: { key: 'root', rootKey: 'root', kind: 'series', title: 'Harbor' },
      item: root,
    });
  });
  const { controller } = setup();
  const child = controller.showMedia(root, hit());
  await new Promise((resolve) => setImmediate(resolve));
  await controller.showScope({ key: 'root', rootKey: 'root', kind: 'series', title: 'Harbor' });
  assert.equal(oldSignal.aborted, true);
  reply(Response.json(envelope(hit())));
  await child;
  assert.equal(controller.state.overview.item.key, 'root');
  assert.equal(controller.state.overview.item.recordedPlays, 999);
});
test('returned search paths deduplicate ancestry without inventing direct hits or children', () => {
  const first = hit(),
    second = { ...hit('root~tv~1:2'), episodeNumber: 2 };
  const tree = mediaDiscoveryTree([first, second]);
  assert.equal(tree.length, 1);
  assert.equal(tree[0].hit, undefined);
  assert.equal(tree[0].children.length, 1);
  assert.equal(tree[0].children[0].children.length, 2);
  assert.equal(tree[0].children[0].children[1].hit.key, second.key);
});
test('grouped season art requires distinct own provenance; safe flat fallback is bounded/deduplicated', () => {
  const own = {
    url: '/api/v1/artwork/a',
    key: 'a',
    assetIdentity: 'one',
    originScopeKey: 'season',
    isInherited: false,
  };
  const inherited = {
    ...own,
    url: '/api/v1/artwork/root',
    key: 'b',
    assetIdentity: 'two',
    originScopeKey: 'root',
    isInherited: true,
  };
  assert.deepEqual(
    mediaArtworkSources({ candidates: [inherited], hasDistinctOwn: false }, 'season'),
    [],
  );
  assert.deepEqual(
    mediaArtworkSources({ candidates: [own, inherited], hasDistinctOwn: true }, 'season'),
    [own.url],
  );
  assert.deepEqual(
    mediaArtworkSources({
      candidates: [
        own,
        { ...own, url: '/api/v1/artwork/duplicate' },
        inherited,
        { ...own, url: 'https://provider/secret', assetIdentity: 'remote' },
      ],
      hasDistinctOwn: true,
    }),
    [own.url, inherited.url],
  );
});
test('policy-only inheritance excludes known ancestors without treating unknown/size/numbering as policy failure', () => {
  const eligible = {
    policyEligible: null,
    ancestorPolicyEligible: null,
    ownReasons: [],
    ancestorReasons: [],
  };
  const row = hit();
  assert.equal(cleanupPolicyBlock(row, { ...row, kind: 'season', eligibility: eligible }), false);
  assert.equal(
    cleanupPolicyBlock(row, {
      ...row,
      kind: 'series',
      eligibility: { ...eligible, policyEligible: false },
    }),
    true,
  );
  const otherLeaf = {
    ...row,
    key: 'root~tv~1:2',
    eligibility: { ...eligible, policyEligible: false },
  };
  assert.equal(cleanupPolicyBlock(row, otherLeaf), false);
  assert.equal(
    cleanupPolicyBlock(row, {
      ...row,
      eligibility: {
        ...eligible,
        ancestorPolicyEligible: false,
        ancestorReasons: [{ kind: 'series', scopeKey: 'root' }],
      },
    }),
    true,
  );
});

test('grouped episodes expose coordinates once while flat names retain the server series prefix', () => {
  const { mediaPrimaryTitle } = load(
    path.resolve(__dirname, '../src/utils/media-primary-title.ts'),
  );
  const row = hit();
  assert.equal(mediaPrimaryTitle(row, true), 'S01E01 Crossing');
  assert.equal(mediaPrimaryTitle({ ...row, title: 'S01E01 Crossing' }, true), 'S01E01 Crossing');
  assert.equal(mediaPrimaryTitle(row, false), row.displayTitle);
  assert.equal(mediaPrimaryTitle({ ...row, seasonNumber: null }, true), 'E01 Crossing');
  assert.equal(mediaPrimaryTitle({ ...row, episodeNumber: null }, true), row.title);
});
