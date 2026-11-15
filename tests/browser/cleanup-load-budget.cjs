const assert = require('node:assert/strict');
const budgetMs = 1000;
const strictMode = value => value === '1';
function summary(values, strict, complete = false) {
  assert.ok(values.length > 0);
  const ordered = [...values].sort((a, b) => a - b);
  const withinBudget = ordered.every(value => Number.isFinite(value) && value < budgetMs);
  return { samples: ordered.length, budgetMs, strict, complete, withinBudget,
    strictLatencyPassed: complete && strict && withinBudget,
    min: ordered[0], p50: ordered[Math.ceil(ordered.length * .5) - 1],
    p95: ordered[Math.ceil(ordered.length * .95) - 1], max: ordered.at(-1) };
}
function checkLatency(value, strict) {
  if (strict) assert.ok(Number.isFinite(value) && value < budgetMs, `Action took ${value} ms; strict budget is <${budgetMs} ms.`);
}
module.exports = { strictMode, summary, checkLatency };
