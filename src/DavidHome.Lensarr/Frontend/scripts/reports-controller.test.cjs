const assert = require('node:assert/strict');
const path = require('node:path');
const { test } = require('node:test');
const { ReportsController } = require('./load-typescript.cjs')(
  path.resolve(__dirname, '../src/controllers/reports-controller.ts'),
);
const plan = (id, status = 'notices') => ({ id, name: `Fresh ${id}`, status, revision: 7 });
const page = (items, nextCursor = null) => ({
  items,
  hasMore: !!nextCursor,
  nextCursor,
  pageSize: 100,
});
const deferred = () => {
  let resolve;
  const promise = new Promise((done) => {
    resolve = done;
  });
  return { promise, resolve };
};

test('Keep answer sends current versions once and updates only its committed row without a workspace reload', async (context) => {
  const pending = deferred();
  let calls = 0;
  const controller = new ReportsController(
    {
      admin: true,
      addController() {},
      requestUpdate() {},
      loadPage() {
        assert.fail('No workspace reload');
      },
      run() {
        assert.fail('No global busy operation');
      },
    },
    {},
  );
  const row = {
    id: 'keep',
    batchId: 'plan',
    itemKey: 'movie',
    status: 'pending',
    decisionVersion: 0,
    planRevision: 3,
    canDecide: true,
  };
  const other = { ...row, id: 'other' };
  controller.state.keepRequests = [row, other];
  controller.keepListing.state.items = [row, other];
  controller.keepListing.state.page = 4;
  context.mock.method(globalThis, 'fetch', async (url, options) => {
    calls++;
    assert.equal(url, '/api/v1/keep-requests/keep/decision');
    assert.deepEqual(JSON.parse(options.body), {
      decision: 'accepted',
      expectedVersion: 0,
      expectedPlanRevision: 3,
    });
    return pending.promise;
  });
  const request = controller.decideKeep('keep', 'accepted');
  assert.equal(controller.state.keepDecisions.keep.saving, true);
  assert.equal(await controller.decideKeep('keep', 'declined'), false);
  assert.equal(calls, 1);
  assert.equal(controller.state.keepRequests[0].status, 'pending');
  const committed = {
    ...row,
    status: 'accepted',
    decisionVersion: 1,
    canDecide: false,
    canChangeDecision: true,
  };
  pending.resolve(Response.json(committed));
  assert.equal(await request, true);
  assert.deepEqual(controller.state.keepRequests[0], committed);
  assert.equal(controller.state.keepRequests[1], other);
  assert.equal(controller.keepListing.state.page, 4);
  assert.equal(controller.state.keepDecisions.keep.saving, false);
  assert.match(controller.state.keepDecisions.keep.feedback, /Saved/);
});

test('Keep correction conflict retains the displayed answer and sends the explicit reason and displayed versions', async (context) => {
  const controller = new ReportsController(
    { admin: true, addController() {}, requestUpdate() {} },
    {},
  );
  const row = {
    id: 'keep',
    status: 'accepted',
    decisionVersion: 7,
    planRevision: 4,
    canChangeDecision: true,
  };
  controller.state.keepRequests = [row];
  context.mock.method(globalThis, 'fetch', async (url, options) => {
    assert.deepEqual(JSON.parse(options.body), {
      decision: 'declined',
      expectedVersion: 7,
      expectedPlanRevision: 4,
      reason: 'Keep the manual protection instead',
    });
    return Response.json(
      { error: 'This request changed. Refresh before deciding.' },
      { status: 409 },
    );
  });
  assert.equal(
    await controller.decideKeep('keep', 'declined', 'Keep the manual protection instead'),
    false,
  );
  assert.equal(controller.state.keepRequests[0], row);
  assert.match(controller.state.keepDecisions.keep.error, /Refresh/);
  assert.equal(controller.state.keepDecisions.keep.saving, false);
});
function setup(context, active, preview) {
  const controller = new ReportsController(
    { admin: true, addController() {}, requestUpdate() {} },
    {},
  );
  const calls = [];
  context.mock.method(globalThis, 'fetch', async (url, options) => {
    const address = new URL(url, 'http://local.test');
    calls.push({ path: address.pathname, query: address.searchParams, signal: options.signal });
    if (address.pathname.endsWith('/cleanup/batches')) return active(address, options);
    assert.equal(
      controller.state.selectedBatchVerified,
      true,
      'No data requests before verification',
    );
    if (address.pathname.endsWith('/preview')) {
      assert.equal(address.pathname, `/api/v1/reports/${controller.state.selectedBatch}/preview`);
      if (preview) return preview(address, options);
      return Response.json(
        page([
          { report: { batchId: controller.state.selectedBatch, personId: 'person' }, artwork: {} },
        ]),
      );
    }
    if (address.pathname.endsWith('/cleanup/summary'))
      return Response.json({ smtpConfigured: true });
    return Response.json(page([]));
  });
  return {
    controller,
    calls,
    previews: () => calls.filter((call) => call.path.endsWith('/preview')),
  };
}

test('Cleanup handoff waits for fresh active cursor verification and previews the requested plan once', async (context) => {
  const fixture = setup(context, async (url) =>
    Response.json(
      url.searchParams.has('cursor') ? page([plan('new')]) : page([plan('other')], 'second-page'),
    ),
  );
  const { controller, calls, previews } = fixture;
  controller.selectBatch('new', 'Stale handoff name', 'draft');
  assert.equal(controller.hasActivePlanSelection, false);
  assert.equal(controller.hasConfirmedNoActivePlans, false);
  assert.equal(calls.length, 0);
  await controller.load();
  assert.equal(controller.state.selectedBatch, 'new');
  assert.equal(controller.state.selectedBatchName, 'Fresh new');
  assert.equal(controller.state.selectedBatchStatus, 'notices');
  assert.equal(previews().length, 1);
  const reads = calls.filter((call) => call.path.endsWith('/cleanup/batches'));
  assert.deepEqual(
    reads.map((call) => call.query.get('cursor')),
    [null, 'second-page'],
  );
  assert.ok(
    reads.every(
      (call) => call.query.get('activity') === 'active' && call.query.get('pageSize') === '100',
    ),
  );
});

for (const state of ['missing', 'cancelled', 'completed']) {
  test(`Fresh ${state} handoff clears without loading another plan or any preview`, async (context) => {
    const { controller, calls } = setup(context, async () =>
      Response.json(page([plan('other'), ...(state === 'missing' ? [] : [plan('new', state)])])),
    );
    controller.selectBatch('new', 'Unverified handoff', 'notices');
    await controller.load();
    assert.equal(controller.state.selectedBatch, '');
    assert.equal(controller.hasActivePlanSelection, false);
    assert.equal(calls.length, 1);
  });
}

test('Latest B handoff aborts A verification and ignores its stale successful response', async (context) => {
  const first = deferred();
  const entered = deferred();
  let reads = 0;
  const { controller, calls, previews } = setup(context, async () => {
    if (++reads === 1) {
      entered.resolve();
      return first.promise;
    }
    return Response.json(page([plan('B')]));
  });
  controller.selectBatch('A', 'A', 'notices');
  const obsolete = controller.load();
  await entered.promise;
  controller.selectBatch('B', 'B', 'notices');
  assert.equal(calls[0].signal.aborted, true);
  await controller.load();
  first.resolve(Response.json(page([plan('A')])));
  await obsolete;
  assert.equal(controller.state.selectedBatch, 'B');
  assert.equal(previews().length, 1);
  assert.ok(previews()[0].path.includes('/B/'));
});

test('Explicit clear during pending verification aborts and cannot be undone by a stale response', async (context) => {
  const held = deferred();
  const entered = deferred();
  const { controller, calls, previews } = setup(context, async () => {
    entered.resolve();
    return held.promise;
  });
  controller.selectBatch('A', 'A', 'notices');
  const obsolete = controller.load();
  await entered.promise;
  controller.selectBatch('');
  assert.equal(calls[0].signal.aborted, true);
  held.resolve(Response.json(page([plan('A')])));
  await obsolete;
  assert.equal(controller.state.selectedBatch, '');
  assert.equal(controller.hasConfirmedNoActivePlans, false);
  assert.equal(previews().length, 0);
});

test('Failed handoff verification stays unknown and retry verifies before loading data', async (context) => {
  let fail = true;
  const { controller, calls, previews } = setup(context, async () =>
    fail
      ? Response.json({ error: 'Synthetic failure' }, { status: 503 })
      : Response.json(page([plan('new')])),
  );
  controller.selectBatch('new', 'new', 'notices');
  await controller.load();
  assert.equal(controller.hasConfirmedNoActivePlans, false);
  assert.equal(controller.state.selectedBatch, '');
  assert.equal(calls.length, 1);
  fail = false;
  await controller.refreshActiveBatches();
  assert.equal(controller.state.selectedBatch, 'new');
  assert.equal(previews().length, 1);
});

test('A newer handoff aborts the previous verified preview and ignores its late report', async (context) => {
  const oldPreview = deferred();
  const entered = deferred();
  let current = 'A';
  const { controller, calls, previews } = setup(
    context,
    async () => Response.json(page([plan(current)])),
    async (url) => {
      if (url.pathname.includes('/A/')) {
        entered.resolve();
        return oldPreview.promise;
      }
      return Response.json(page([{ report: { batchId: 'B', personId: 'person' }, artwork: {} }]));
    },
  );
  controller.selectBatch('A', 'A', 'notices');
  const obsolete = controller.load();
  await entered.promise;
  current = 'B';
  controller.selectBatch('B', 'B', 'notices');
  assert.equal(previews()[0].signal.aborted, true);
  await controller.load();
  oldPreview.resolve(
    Response.json(page([{ report: { batchId: 'A', personId: 'old' }, artwork: {} }])),
  );
  await obsolete;
  assert.equal(controller.state.selectedBatch, 'B');
  assert.equal(controller.state.selectedReport, 'B:person');
  assert.deepEqual(
    controller.state.reports.map((report) => report.batchId),
    ['B'],
  );
  assert.equal(previews().length, 2);
  assert.equal(calls.filter((call) => call.path.endsWith('/cleanup/batches')).length, 2);
});

test('Confirmed empty view survives a pending background refresh but a failed read invalidates it', async (context) => {
  let response;
  const { controller } = setup(context, async () =>
    response ? response.promise : Response.json(page([])),
  );
  assert.equal(
    controller.hasConfirmedNoActivePlans,
    false,
    'Initial unknown is never an empty result',
  );
  await controller.load();
  assert.equal(controller.hasConfirmedNoActivePlans, true);
  response = deferred();
  const refresh = controller.refreshActiveBatches();
  assert.equal(controller.batchListing.state.loading, true);
  assert.equal(
    controller.hasConfirmedNoActivePlans,
    true,
    'Keep the confirmed empty DOM while refreshing',
  );
  assert.equal(
    controller.batchOptionsVerified,
    false,
    'Cached visual context is not fresh verification',
  );
  assert.equal(
    controller.hasActivePlanSelection,
    false,
    'An empty visual cannot authorize plan actions',
  );
  response.resolve(Response.json({ error: 'Synthetic outage' }, { status: 503 }));
  await refresh;
  assert.equal(
    controller.hasConfirmedNoActivePlans,
    false,
    'A failed refresh is unknown, never a fresh empty result',
  );
  assert.match(controller.batchListing.state.error, /Synthetic outage/);
  response = null;
  await controller.refreshActiveBatches();
  assert.equal(controller.hasConfirmedNoActivePlans, true);
});

test('A background refresh replaces the confirmed empty visual when real active options arrive', async (context) => {
  let response;
  const { controller } = setup(context, async () =>
    response ? response.promise : Response.json(page([])),
  );
  await controller.load();
  assert.equal(controller.hasConfirmedNoActivePlans, true);
  response = deferred();
  const refresh = controller.refreshActiveBatches();
  assert.equal(controller.hasConfirmedNoActivePlans, true);
  response.resolve(Response.json(page([plan('new-plan')])));
  await refresh;
  assert.equal(controller.hasConfirmedNoActivePlans, false);
  assert.equal(controller.state.batches[0].id, 'new-plan');
});

test('Explicit clear and fresh page loading reset the last empty visual context', async (context) => {
  let response;
  const { controller } = setup(context, async () =>
    response ? response.promise : Response.json(page([])),
  );
  await controller.load();
  assert.equal(controller.hasConfirmedNoActivePlans, true);
  controller.selectBatch('');
  assert.equal(controller.hasConfirmedNoActivePlans, false);
  response = deferred();
  const loading = controller.load();
  assert.equal(
    controller.hasConfirmedNoActivePlans,
    false,
    'A new page intent must wait for its own verification',
  );
  response.resolve(Response.json(page([])));
  await loading;
  assert.equal(controller.hasConfirmedNoActivePlans, true);
});
