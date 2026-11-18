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
  assert.equal(
    controller.state.keepDecisions.keep.feedback,
    'Saved. This exact scope is preserved.',
  );
});

test('Declining a keep request reports the saved outcome without claiming an active rule match', async (context) => {
  const controller = new ReportsController(
    { admin: true, addController() {}, requestUpdate() {} },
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
  controller.state.keepRequests = [row];
  controller.keepListing.state.items = [row];
  context.mock.method(globalThis, 'fetch', async (url, options) => {
    assert.equal(url, '/api/v1/keep-requests/keep/decision');
    assert.equal(JSON.parse(options.body).decision, 'declined');
    return Response.json({ ...row, status: 'declined', decisionVersion: 1 });
  });

  assert.equal(await controller.decideKeep('keep', 'declined', 'Use the separate rule'), true);
  assert.equal(
    controller.state.keepDecisions.keep.feedback,
    'Saved. Keep request declined. Any independent preservation rules, if present, are unchanged.',
  );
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
    if (address.pathname.endsWith('/recipient-status')) {
      assert.equal(
        address.pathname,
        `/api/v1/reports/${controller.state.selectedBatch}/recipient-status`,
      );
      const response = preview
        ? await preview(address, options)
        : Response.json(
            page([
              {
                report: {
                  batchId: controller.state.selectedBatch,
                  personId: 'person',
                  name: 'Person',
                },
                artwork: {},
              },
            ]),
          );
      const result = await response.json();
      return Response.json({
        ...result,
        items: result.items.map((item) => ({
          ...item,
          personId: item.report.personId,
          name: item.report.name ?? 'Person',
          disposition: 'eligible',
        })),
      });
    }
    if (address.pathname.endsWith('/cleanup/summary'))
      return Response.json({ smtpConfigured: true });
    return Response.json(page([]));
  });
  return {
    controller,
    calls,
    previews: () => calls.filter((call) => call.path.endsWith('/recipient-status')),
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

test('Delivery progress stays on the selected plan and polling skips busy, modal, pending and inactive views', async (context) => {
  const { controller, calls } = setup(context, async () => Response.json(page([plan('A')])));
  const workspace = controller.workspace;
  workspace.page = 'reports';
  workspace.busy = false;
  workspace.modal = null;
  await controller.load();
  await controller.deliveryListing.load(new URLSearchParams({ search: 'Sophie' }));
  const before = calls.length;
  await controller.refreshDeliveries();
  assert.equal(calls.length, before + 1);
  assert.equal(calls.at(-1).path, '/api/v1/reports/deliveries');
  assert.equal(calls.at(-1).query.get('batch'), 'A');
  assert.equal(calls.at(-1).query.get('search'), 'Sophie');
  assert.equal(controller.deliveryListing.searchTerm, 'Sophie');
  workspace.busy = true;
  await controller.refreshDeliveries();
  workspace.busy = false;
  workspace.modal = 'confirmation';
  await controller.refreshDeliveries();
  workspace.modal = null;
  controller.deliveryListing.state.loading = true;
  await controller.refreshDeliveries();
  controller.deliveryListing.state.loading = false;
  workspace.page = 'library';
  await controller.refreshDeliveries();
  assert.equal(
    calls.length,
    before + 1,
    'No hidden request, global reload or mutation from paused polling',
  );
});

test('Failed-only retry sends the reviewed fingerprint and explicit continuation, refreshes only deliveries and retains a failed review', async (context) => {
  let action;
  let posts = 0;
  let conflict = true;
  const review = {
    batchId: 'A',
    revision: 7,
    fingerprint: 'f'.repeat(64),
    items: [
      {
        id: 'failed',
        recipientName: 'Named recipient',
        recipient: 'person@example.test',
        canRetry: true,
      },
    ],
    eligibleCount: 1,
    blockedCount: 1,
    remainingFailedCount: 5,
    nextAfterId: 'next-100',
  };
  const controller = new ReportsController(
    {
      admin: true,
      page: 'reports',
      addController() {},
      requestUpdate() {},
      notify() {},
      confirm(title, description, required, callback) {
        assert.equal(required, 'RETRY FAILED NOTICES');
        assert.match(description, /Accepted, excluded, sending and uncertain/);
        action = callback;
      },
      loadPage() {
        assert.fail('Retry cannot reload the workspace');
      },
    },
    {},
  );
  controller.state.batches = [plan('A')];
  controller.state.selectedBatch = 'A';
  controller.state.selectedBatchVerified = true;
  context.mock.method(globalThis, 'fetch', async (url, options) => {
    const address = new URL(url, 'http://local.test');
    if (address.pathname.endsWith('/failed-retry')) {
      if (options.method === 'GET') {
        assert.equal(address.searchParams.get('afterId'), 'review-after');
        return Response.json(review);
      }
      ++posts;
      assert.deepEqual(JSON.parse(options.body), {
        expectedRevision: 7,
        fingerprint: review.fingerprint,
        afterId: 'review-after',
        confirmation: 'RETRY FAILED NOTICES',
      });
      return conflict
        ? Response.json({ error: 'Reviewed set changed' }, { status: 409 })
        : Response.json({
            queued: 1,
            blocked: 1,
            remainingFailedCount: 5,
            nextAfterId: 'next-100',
          });
    }
    assert.equal(address.pathname, '/api/v1/reports/deliveries');
    assert.equal(options.method, 'GET');
    return Response.json(page([]));
  });
  await controller.reviewFailed('review-after');
  controller.confirmFailedRetry();
  await assert.rejects(action, /Reviewed set changed/);
  assert.equal(controller.state.failedReview.fingerprint, review.fingerprint);
  conflict = false;
  await action();
  assert.equal(posts, 2);
  assert.equal(controller.state.failedReview, null);
  assert.equal(controller.state.nextFailedAfter, 'next-100');
  assert.equal(controller.state.remainingFailedCount, 5);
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

test('Typed recipient and configuration conflicts stay actionable without reopening manual recipient review', async (context) => {
  const opened = [];
  const calls = [];
  const workspace = {
    admin: true,
    modal: 'recipientReview',
    busy: true,
    addController() {},
    requestUpdate() {},
    openModal: async (name) => opened.push(name),
  };
  const controller = new ReportsController(workspace, {});
  controller.state.selectedBatch = 'plan';
  let kind = 'preparationConflict';
  context.mock.method(globalThis, 'fetch', async (url, options) => {
    calls.push({ url, method: options.method });
    if (url.endsWith('/preparation'))
      return Response.json({
        revision: 1,
        summary: {
          total: 2,
          eligible: 1,
          heldReview: 1,
          heldBlocked: 0,
          excludable: 0,
          existing: 0,
          existingNeedsReview: 0,
        },
        canQueue: true,
        blocker: null,
      });
    return Response.json(
      {
        error: 'Current server explanation',
        noticePreparation: {
          kind,
          reason: 'smtpNotConfigured',
          personId: null,
          action: 'openSettings',
        },
      },
      { status: 400 },
    );
  });
  await assert.rejects(controller.sendNotices(), /Current server explanation/);
  assert.deepEqual(opened, []);
  assert.equal(workspace.modal, null);
  assert.equal(controller.state.preparationProblem.action, 'openSettings');
  assert.equal(controller.state.preparationMessage, 'Current server explanation');
  kind = 'recipientReview';
  await assert.rejects(controller.sendNotices(), /Current server explanation/);
  assert.deepEqual(opened, []);
  assert.equal(workspace.modal, null);
  assert.equal(controller.state.preparationProblem.action, 'openSettings');
  assert.equal(controller.state.preparationMessage, 'Current server explanation');
  assert.equal(calls.filter((call) => call.method === 'POST').length, 2);
  assert.equal(calls.filter((call) => call.url.endsWith('/preparation')).length, 0);
});
