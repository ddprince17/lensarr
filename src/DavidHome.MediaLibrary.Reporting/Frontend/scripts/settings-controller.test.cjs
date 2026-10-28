const assert = require('node:assert/strict');
const path = require('node:path');
const { test } = require('node:test');
const loadTypeScript = require('./load-typescript.cjs');
const { SettingsController } = loadTypeScript(
  path.resolve(__dirname, '../src/controllers/settings-controller.ts'),
);

function setup() {
  const workspace = {
    modal: null,
    requestUpdate() {},
    addController() {},
    async openModal(name) {
      this.modal = name;
    },
    async loadPage() {},
  };
  const controller = new SettingsController(workspace, {});
  controller.state.connections = [
    { id: 'plex', name: 'Home Plex', kind: 'plex', sharedMediaGroupId: 'old', storageRoots: [] },
    { id: 'jf', name: 'Jellyfin', kind: 'jellyfin', sharedMediaGroupId: 'old', storageRoots: [] },
    {
      id: 'other',
      name: 'Other Plex',
      kind: 'plex',
      sharedMediaGroupId: 'another',
      storageRoots: [],
    },
    {
      id: 'fourth',
      name: 'Fourth server',
      kind: 'jellyfin',
      sharedMediaGroupId: 'another',
      storageRoots: [],
    },
    { id: 'tautulli', name: 'History', kind: 'tautulli', storageRoots: [] },
  ];
  return controller;
}

test('editing derives shared-media choices without mutating saved connection settings', () => {
  const controller = setup();
  controller.editConnection(controller.state.connections[0]);
  assert.deepEqual(controller.state.formConnection.sharedMediaConnectionIds, ['jf']);
  controller.unlinkSharedMedia('jf');
  assert.deepEqual(controller.state.formConnection.sharedMediaConnectionIds, []);
  assert.equal(controller.state.connections[0].sharedMediaGroupId, 'old');
  assert.equal(controller.state.connections[1].sharedMediaGroupId, 'old');
  assert.equal(controller.workspace.modal, 'connection');
});

test('linking an existing sharing group includes its members, preserves edits and prevents invalid choices', () => {
  const controller = setup();
  controller.editConnection(controller.state.connections[0]);
  controller.state.formConnection.name = 'Unsaved edit';
  controller.linkSharedMedia('other');
  assert.deepEqual(controller.state.formConnection.sharedMediaConnectionIds, [
    'jf',
    'other',
    'fourth',
  ]);
  controller.linkSharedMedia('other');
  controller.linkSharedMedia('plex');
  controller.linkSharedMedia('tautulli');
  controller.linkSharedMedia('missing');
  assert.equal(controller.state.formConnection.sharedMediaConnectionIds.length, 3);
  assert.equal(controller.state.formConnection.name, 'Unsaved edit');
  controller.unlinkSharedMedia('other');
  assert.deepEqual(controller.state.formConnection.sharedMediaConnectionIds, ['jf', 'fourth']);
});

test('sharing choices persist only on save and failed saves retain the reviewed form', async (context) => {
  const controller = setup();
  controller.editConnection(controller.state.connections[0]);
  controller.unlinkSharedMedia('jf');
  const requests = [];
  let failed = true;
  context.mock.method(globalThis, 'fetch', async (url, options) => {
    requests.push({ url, ...options });
    return {
      ok: !failed,
      status: failed ? 409 : 200,
      async json() {
        return { error: 'Sharing choices changed. Review them again.' };
      },
      async text() {
        return '{}';
      },
    };
  });
  assert.equal(requests.length, 0);
  await assert.rejects(
    () => controller.saveConnection(controller.state.formConnection),
    /Sharing choices changed/,
  );
  assert.equal(controller.workspace.modal, 'connection');
  assert.deepEqual(controller.state.formConnection.sharedMediaConnectionIds, []);
  failed = false;
  await controller.saveConnection(controller.state.formConnection);
  assert.equal(requests[1].url, '/api/v1/connections/plex');
  assert.deepEqual(JSON.parse(requests[1].body).sharedMediaConnectionIds, []);
  assert.equal(controller.workspace.modal, null);
});
