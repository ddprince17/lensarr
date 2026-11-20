const assert = require('node:assert/strict');
const path = require('node:path');
const { test } = require('node:test');
const load = require('./load-typescript.cjs');
const { cleanupOutcome, cleanupFailureDetail } = load(
  path.resolve(__dirname, '../src/utils/cleanup-outcome.ts'),
);
const target = (status, actions = [], extra = {}) => ({ status, actions, ...extra });
const action = (kind, status) => ({ kind, status });

test('all skipped HTTP failures show zero confirmed changes rather than success', () => {
  const outcome = cleanupOutcome({ targets: [target('skipped'), target('skipped')] });
  assert.equal(outcome.label, 'No confirmed changes');
  assert.match(
    outcome.summary,
    /^0 titles with confirmed file deletion · 0 confirmed monitoring changes · 2 skipped/,
  );
  assert.match(outcome.heading, /without confirmed media changes/);
});
test('monitoring-only and mixed deletion outcomes remain partial', () => {
  const outcome = cleanupOutcome({
    targets: [target('skipped', [action('unmonitor', 'succeeded'), action('delete', 'skipped')])],
  });
  assert.equal(outcome.label, 'Partial cleanup');
  assert.match(
    outcome.summary,
    /^0 titles with confirmed file deletion · 1 confirmed monitoring change/,
  );
  assert.equal(
    cleanupOutcome({ targets: [target('deleted'), target('skipped')] }).label,
    'Partial cleanup',
  );
});
test('uncertain and legacy attempted outcomes cannot claim zero changes or success', () => {
  for (const item of [
    target('uncertain'),
    target('failed', [], { attemptedAt: '2026-11-20' }),
    target('skipped', [action('delete', 'uncertain')]),
  ]) {
    assert.equal(cleanupOutcome({ targets: [item] }).label, 'Verification required');
  }
  assert.equal(cleanupOutcome({ targets: [target('deleted')] }).label, 'Cleanup completed');
  assert.equal(
    cleanupOutcome({
      targets: [target('pending', [], { deletedSourceItemIds: ['one-confirmed-copy'] })],
    }).label,
    'Partial cleanup',
  );
});
test('compact summaries use all frozen outcomes independently of an empty visible page', () => {
  const outcome = cleanupOutcome({
    targets: [],
    targetCount: 441,
    deletedTargetCount: 0,
    changedTargetCount: 1,
    monitoringSucceededCount: 1,
    skippedTargetCount: 440,
    failedTargetCount: 1,
    uncertainTargetCount: 0,
  });
  assert.equal(outcome.label, 'Partial cleanup');
  assert.match(outcome.summary, /440 skipped · 1 failed/);
  assert.equal(cleanupOutcome({ targets: [], targetCount: 441 }).label, 'Outcomes unavailable');
});
test('failure detail names only recorded actual context and leaves historical provider unknown', () => {
  assert.match(
    cleanupFailureDetail({
      executionFailure: {
        phase: 'Inventory verification',
        provider: 'jellyfin',
        connectionName: 'Media',
        httpStatus: 400,
      },
    }),
    /Inventory verification · jellyfin · Media · HTTP 400/,
  );
  assert.match(
    cleanupFailureDetail({ result: 'The provider returned HTTP 400. Verify its URL.' }),
    /check and provider were not recorded/,
  );
  assert.equal(cleanupFailureDetail({ result: 'Retained by the final review.' }), null);
});
