const { test } = require('node:test');
const assert = require('node:assert/strict');
const { strictMode, summary, checkLatency } = require('./cleanup-load-budget.cjs');
test('strict mode requires explicit 1 and report mode never claims latency acceptance', () => {
  for (const value of [undefined, '', '0', 'true']) {
    assert.equal(strictMode(value), false);
    assert.equal(summary([100], strictMode(value)).strictLatencyPassed, false);
  }
  assert.equal(summary([100], false, true).strictLatencyPassed, false);
  assert.equal(strictMode('1'), true);
  assert.equal(summary([100], true).strictLatencyPassed, false);
  assert.equal(summary([100], true, true).strictLatencyPassed, true);
});
test('every sample remains visible and the strict bound is exclusive and unchanged', () => {
  assert.doesNotThrow(() => checkLatency(999.9, true));
  for (const value of [1000, 1071, NaN]) assert.throws(() => checkLatency(value, true));
  assert.doesNotThrow(() => checkLatency(1071, false));
  assert.deepEqual(summary([100, 1071, 200], false), {
    samples: 3, budgetMs: 1000, strict: false, complete: false, withinBudget: false,
    strictLatencyPassed: false, min: 100, p50: 200, p95: 1071, max: 1071,
  });
  assert.equal(summary([100, 1071], true).strictLatencyPassed, false);
});
