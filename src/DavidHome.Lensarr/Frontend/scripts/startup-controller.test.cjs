const assert = require('node:assert/strict');
const path = require('node:path');
const { test } = require('node:test');
const loadTypeScript = require('./load-typescript.cjs');
const { StartupController } = loadTypeScript(
  path.resolve(__dirname, '../src/controllers/startup-controller.ts'),
);
const flush = () => new Promise((resolve) => setImmediate(resolve));
const snapshot = (status, extra = {}) => ({
  status,
  phase: 'reporting',
  message: 'Preparing library data',
  identityReady: false,
  ready: status === 'ready',
  completedSteps: 1,
  totalSteps: 6,
  elapsedMilliseconds: 2000,
  phaseElapsedMilliseconds: 1000,
  errorCode: null,
  ...extra,
});

test('startup polls independently of login and releases each capability once without any POST', async (context) => {
  let current = snapshot('running');
  const methods = [];
  context.mock.method(globalThis, 'fetch', async (_, options) => {
    methods.push(options.method);
    return Response.json(current);
  });
  let identity = 0;
  const ready = [];
  const controller = new StartupController(
    () => {},
    async () => ++identity,
    async (first) => ready.push(first),
  );
  context.after(() => controller.disconnect());
  controller.connect();
  await flush();
  assert.equal(identity, 0);
  current = snapshot('running', { identityReady: true });
  await controller.check();
  await controller.check();
  assert.equal(identity, 1);
  current = snapshot('ready', { identityReady: true });
  await controller.check();
  await controller.check();
  assert.deepEqual(ready, [true]);
  current = snapshot('running', { identityReady: true });
  controller.preparing();
  await flush();
  assert.equal(identity, 2);
  current = snapshot('ready', { identityReady: true });
  await controller.check();
  assert.deepEqual(
    ready,
    [true, false],
    'A later server preparation must not reroute or replay actions.',
  );
  assert.ok(methods.every((method) => method === 'GET'));
});

test('startup deduplicates reads and ignores a late result after disconnect', async (context) => {
  let finish;
  let signal;
  let requests = 0;
  context.mock.method(globalThis, 'fetch', (_, options) => {
    ++requests;
    signal = options.signal;
    return new Promise((resolve) => {
      finish = resolve;
    });
  });
  let callbacks = 0;
  const controller = new StartupController(
    () => {},
    async () => ++callbacks,
    async () => ++callbacks,
  );
  controller.connect();
  await controller.check();
  assert.equal(requests, 1);
  controller.disconnect();
  assert.equal(signal.aborted, true);
  finish(Response.json(snapshot('ready', { identityReady: true })));
  await flush();
  assert.equal(controller.state, null);
  assert.equal(callbacks, 0);
});

test('terminal preparation failure stops automatic polling and Check again is read-only', async (context) => {
  context.mock.timers.enable({ apis: ['setTimeout'] });
  let requests = 0;
  context.mock.method(globalThis, 'fetch', async () => {
    ++requests;
    return Response.json(snapshot('failed', { errorCode: 'initialization_failed' }));
  });
  const controller = new StartupController(
    () => {},
    async () => assert.fail('identity opened'),
    async () => assert.fail('reporting opened'),
  );
  context.after(() => controller.disconnect());
  controller.connect();
  await flush();
  context.mock.timers.tick(60000);
  await flush();
  assert.equal(requests, 1);
  await controller.check();
  assert.equal(requests, 2);
  assert.equal(controller.state.status, 'failed');
});

test('unavailable status transport uses bounded retries and can recover on an explicit read', async (context) => {
  context.mock.timers.enable({ apis: ['setTimeout'] });
  let requests = 0;
  let online = false;
  context.mock.method(globalThis, 'fetch', async () => {
    ++requests;
    if (!online) throw new Error('offline');
    return Response.json(snapshot('ready', { identityReady: true }));
  });
  let ready = 0;
  const controller = new StartupController(
    () => {},
    async () => {},
    async () => ++ready,
  );
  context.after(() => controller.disconnect());
  controller.connect();
  for (let index = 0; index < 8; ++index) {
    await flush();
    context.mock.timers.tick(15000);
  }
  await flush();
  assert.equal(requests, 5);
  assert.equal(controller.error, true);
  online = true;
  await controller.check();
  assert.equal(ready, 1);
  assert.equal(controller.error, false);
});
