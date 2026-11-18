const assert = require('node:assert/strict');
const path = require('node:path');
const { test } = require('node:test');
const loadTypeScript = require('./load-typescript.cjs');
const { canSelectKeepRequest, submitBulkKeepDecision, maximumBulkKeepRequests } = loadTypeScript(
  path.resolve(__dirname, '../src/services/keep-bulk-decision.ts'),
);

const pending = (id) => ({
  id,
  status: 'pending',
  decisionVersion: 0,
  planRevision: 8,
  canDecide: true,
});

test('Bulk decision sends one explicit versioned selection and returns the authoritative rows', async (context) => {
  const requests = [pending('first'), pending('second')];
  const updated = requests.map((request) => ({
    ...request,
    status: 'declined',
    decisionVersion: 1,
    canDecide: false,
  }));
  let calls = 0;
  context.mock.method(globalThis, 'fetch', async (url, options) => {
    calls++;
    assert.equal(url, '/api/v1/keep-requests/decisions/bulk');
    assert.equal(options.method, 'POST');
    assert.deepEqual(JSON.parse(options.body), {
      decision: 'declined',
      items: [
        {
          id: 'first',
          expectedVersion: 0,
          expectedPlanRevision: 8,
          expectedStatus: 'pending',
        },
        {
          id: 'second',
          expectedVersion: 0,
          expectedPlanRevision: 8,
          expectedStatus: 'pending',
        },
      ],
    });
    return Response.json({
      items: updated,
      selected: 2,
      changed: 2,
      unchanged: 0,
      decision: 'declined',
    });
  });

  const result = await submitBulkKeepDecision(requests, 'declined');

  assert.equal(calls, 1);
  assert.equal(result.changed, 2);
  assert.deepEqual(result.items, updated);
});

test('Bulk decision accepts only one to one hundred pending requests available for decision', async (context) => {
  let calls = 0;
  context.mock.method(globalThis, 'fetch', async () => {
    calls++;
    return Response.json({});
  });

  assert.equal(maximumBulkKeepRequests, 100);
  assert.equal(canSelectKeepRequest(pending('eligible')), true);
  assert.equal(canSelectKeepRequest({ ...pending('terminal'), status: 'declined' }), false);
  assert.equal(canSelectKeepRequest({ ...pending('blocked'), canDecide: false }), false);
  await assert.rejects(() => submitBulkKeepDecision([], 'accepted'), /1 to 100 pending/);
  await assert.rejects(
    () =>
      submitBulkKeepDecision(
        Array.from({ length: 101 }, (_, index) => pending(String(index))),
        'accepted',
      ),
    /1 to 100 pending/,
  );
  await assert.rejects(
    () => submitBulkKeepDecision([{ ...pending('ineligible'), canDecide: false }], 'accepted'),
    /1 to 100 pending/,
  );
  assert.equal(calls, 0);
});
