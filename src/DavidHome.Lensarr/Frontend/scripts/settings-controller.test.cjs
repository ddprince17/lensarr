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
    notifications: [],
    notify(message) {
      this.notifications.push(message);
    },
    requestUpdate() {},
    addController() {},
    async openModal(name) {
      this.modal = name;
    },
    async loadPage() {},
    pollCalls: 0,
    async poll() {
      this.pollCalls++;
    },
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

test('connection refresh loads current health and per-connection queue state together', async (context) => {
  const controller = setup();
  const connections = [{ id: 'new-jellyfin', enabled: true, lastSuccessfulSync: null }];
  const overview = {
    running: false,
    queued: true,
    allConnectionsQueued: false,
    queuedConnectionIds: ['new-jellyfin'],
    connections: [],
  };
  const requests = [];
  let failOverview = false;
  context.mock.method(globalThis, 'fetch', async (url, options) => {
    requests.push({ url, ...options });
    const sync = url === '/api/v1/sync?pageSize=1';
    return {
      ok: !(sync && failOverview),
      status: sync && failOverview ? 503 : 200,
      async text() {
        return JSON.stringify(sync ? overview : connections);
      },
      async json() {
        return { error: 'Sync status is temporarily unavailable.' };
      },
    };
  });

  await controller.loadConnections();
  assert.deepEqual(
    requests.map(({ url, method }) => [url, method]),
    [
      ['/api/v1/connections', 'GET'],
      ['/api/v1/sync?pageSize=1', 'GET'],
    ],
  );
  assert.deepEqual(controller.state.connections, connections);
  assert.deepEqual(controller.state.syncOverview, overview);

  connections[0].lastSuccessfulSync = '2026-10-28T12:00:00Z';
  failOverview = true;
  await assert.rejects(
    () => controller.loadConnections(),
    /Sync status is temporarily unavailable/,
  );
  assert.equal(controller.state.connections[0].lastSuccessfulSync, null);
  assert.deepEqual(controller.state.syncOverview, overview);
});

test('sync actions target the selected connection or all enabled connections and refresh status', async (context) => {
  const controller = setup();
  const requests = [];
  context.mock.method(globalThis, 'fetch', async (url, options) => {
    requests.push({ url, ...options });
    return {
      ok: true,
      status: options.method === 'POST' ? 202 : 200,
      async text() {
        return options.method === 'POST'
          ? ''
          : JSON.stringify(url.endsWith('/connections') ? [] : { queued: true });
      },
    };
  });

  await controller.syncLibrary('server / special');
  await controller.syncLibrary();
  assert.deepEqual(
    requests.filter(({ method }) => method === 'POST').map(({ url }) => url),
    ['/api/v1/sync/server%20%2F%20special', '/api/v1/sync'],
  );
  assert.equal(requests.filter(({ method }) => method === 'GET').length, 4);
  assert.equal(controller.workspace.pollCalls, 2);
  assert.equal(controller.state.syncOverview.queued, true);
});

test('a rejected sync preserves connection health and propagates the error', async (context) => {
  const controller = setup();
  const connections = structuredClone(controller.state.connections);
  let requests = 0;
  context.mock.method(globalThis, 'fetch', async () => {
    requests++;
    return {
      ok: false,
      status: 503,
      async json() {
        return { error: 'The sync queue is temporarily unavailable. Try again.' };
      },
    };
  });

  await assert.rejects(
    () => controller.syncLibrary('plex'),
    /sync queue is temporarily unavailable/,
  );
  assert.deepEqual(controller.state.connections, connections);
  assert.equal(controller.state.syncOverview, null);
  assert.equal(controller.workspace.pollCalls, 0);
  assert.equal(requests, 1);
});

function smtpSetup() {
  const controller = setup();
  controller.state.settings = {
    syncMinutes: 30,
    aiKey: 'unsaved-ai-key',
    smtp: {
      host: 'smtp.draft.example.test',
      port: 465,
      security: 'ssl',
      allowSelfSignedCertificates: false,
      username: 'draft-user',
      password: 'draft-password',
      fromAddress: 'sender@example.test',
      fromName: 'Lensarr test',
      hasPassword: true,
    },
  };
  controller.state.smtpTestRecipient = ' recipient@example.test ';
  return controller;
}

test('SMTP tests submit drafts without saving, prevent duplicates and keep acceptance beside the form', async (context) => {
  const controller = smtpSetup();
  controller.state.settings.smtp.allowSelfSignedCertificates = true;
  const settings = structuredClone(controller.state.settings);
  controller.state.smtpTestError = 'Previous failure';
  controller.state.smtpTestMessage = 'Previous acceptance';
  const requests = [];
  let finish;
  context.mock.method(globalThis, 'fetch', (url, options) => {
    requests.push({ url, ...options });
    return new Promise((resolve) => {
      finish = resolve;
    });
  });

  const sending = controller.testSmtp();
  assert.equal(controller.state.smtpTesting, true);
  assert.equal(controller.state.smtpTestError, '');
  assert.equal(controller.state.smtpTestMessage, '');
  await controller.testSmtp();
  assert.equal(requests.length, 1);
  assert.equal(requests[0].url, '/api/v1/settings/smtp/test');
  assert.equal(requests[0].method, 'POST');
  assert.deepEqual(JSON.parse(requests[0].body), {
    smtp: settings.smtp,
    recipient: 'recipient@example.test',
  });
  assert.equal(JSON.parse(requests[0].body).smtp.allowSelfSignedCertificates, true);
  assert.deepEqual(controller.workspace.notifications, []);
  finish({
    ok: true,
    status: 200,
    async text() {
      return JSON.stringify({ message: 'The SMTP server accepted the test email.' });
    },
  });
  await sending;
  assert.equal(controller.state.smtpTesting, false);
  assert.deepEqual(controller.state.settings, settings);
  assert.equal(controller.state.smtpTestMessage, 'The SMTP server accepted the test email.');
  assert.equal(controller.state.smtpTestError, '');
  assert.deepEqual(controller.workspace.notifications, []);
});

test('failed SMTP tests preserve draft values and allow another attempt', async (context) => {
  const controller = smtpSetup();
  const settings = structuredClone(controller.state.settings);
  context.mock.method(globalThis, 'fetch', async () => ({
    ok: false,
    status: 502,
    async json() {
      return {
        error: 'SMTP authentication failed. Server detail: 535 5.7.139 SMTP AUTH disabled.',
      };
    },
  }));

  await controller.testSmtp();
  assert.equal(controller.state.smtpTesting, false);
  assert.equal(
    controller.state.smtpTestError,
    'SMTP authentication failed. Server detail: 535 5.7.139 SMTP AUTH disabled.',
  );
  assert.equal(controller.state.smtpTestMessage, '');
  assert.deepEqual(controller.state.settings, settings);
  assert.equal(controller.state.smtpTestRecipient, ' recipient@example.test ');
  assert.deepEqual(controller.workspace.notifications, []);
});

test('retrying SMTP sends current edited fields without reloading the page and replaces the failure', async (context) => {
  const controller = smtpSetup();
  const requests = [];
  let loads = 0;
  controller.workspace.loadPage = async () => {
    loads++;
  };
  context.mock.method(globalThis, 'fetch', async (url, options) => {
    requests.push({ url, method: options.method, body: JSON.parse(options.body) });
    return {
      ok: requests.length > 1,
      status: requests.length > 1 ? 200 : 502,
      async json() {
        return { error: '535 Authentication failed.' };
      },
      async text() {
        return JSON.stringify({ message: 'SMTP accepted the retried test.' });
      },
    };
  });
  await controller.testSmtp();
  assert.equal(controller.state.smtpTestError, '535 Authentication failed.');
  controller.state.settings.smtp.host = 'smtp.corrected.example.test';
  controller.state.settings.smtp.password = 'corrected-password';
  controller.state.smtpTestRecipient = 'corrected@example.test';
  await controller.testSmtp();
  assert.equal(requests.length, 2);
  assert.equal(requests[1].url, '/api/v1/settings/smtp/test');
  assert.equal(requests[1].method, 'POST');
  assert.equal(requests[1].body.smtp.host, 'smtp.corrected.example.test');
  assert.equal(requests[1].body.smtp.password, 'corrected-password');
  assert.equal(requests[1].body.recipient, 'corrected@example.test');
  assert.equal(loads, 0);
  assert.equal(controller.state.smtpTestError, '');
  assert.equal(controller.state.smtpTestMessage, 'SMTP accepted the retried test.');
});

test('network failures stay in SMTP feedback and allow a retry', async (context) => {
  const controller = smtpSetup();
  context.mock.method(globalThis, 'fetch', async () => {
    throw new TypeError('Failed to fetch');
  });
  await controller.testSmtp();
  assert.match(controller.state.smtpTestError, /could not reach Lensarr/);
  assert.equal(controller.state.smtpTesting, false);
  assert.equal(controller.state.settings.smtp.password, 'draft-password');
});

test('SMTP tests leave blank passwords blank so the server can reuse the saved secret', async (context) => {
  const controller = smtpSetup();
  controller.state.settings.smtp.password = '';
  let submitted;
  context.mock.method(globalThis, 'fetch', async (_url, options) => {
    submitted = JSON.parse(options.body);
    return {
      ok: true,
      status: 200,
      async text() {
        return JSON.stringify({ message: 'Accepted.' });
      },
    };
  });
  await controller.testSmtp();
  assert.equal(submitted.smtp.password, '');
  assert.equal(submitted.smtp.hasPassword, true);
});
