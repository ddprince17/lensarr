const assert = require('node:assert/strict');
const path = require('node:path');
const { test } = require('node:test');
const loadTypeScript = require('./load-typescript.cjs');
const { syncDuration, syncPhaseLabel } = loadTypeScript(
  path.resolve(__dirname, '../src/utils/sync-progress.ts'),
);

test('import progress describes actual stages without invented completion or estimates', () => {
  assert.equal(syncPhaseLabel('readingCounters'), 'Reading user counters');
  assert.equal(syncPhaseLabel('updatingReports'), 'Updating reports');
  assert.equal(syncPhaseLabel('committing'), 'Finishing save');
  assert.equal(syncPhaseLabel('new-stage'), 'Importing library data');
  assert.equal(syncDuration(0), '0s');
  assert.equal(syncDuration(8806.6), '8s');
  assert.equal(syncDuration(381735.6), '6m 21s');
  assert.equal(syncDuration(3600999), '1h 0m 0s');
  assert.equal(syncDuration(-1), '0s');
  assert.equal(syncDuration(NaN), '0s');
});

const { syncProgress } = loadTypeScript(
  path.resolve(__dirname, '../src/templates/sync-progress.ts'),
);
const textOf = (value) => {
  if (value == null || typeof value === 'symbol') return '';
  if (Array.isArray(value)) return value.map(textOf).join('');
  if (value.strings && value.values)
    return value.strings.reduce(
      (text, part, index) => text + part + textOf(value.values[index]),
      '',
    );
  return String(value);
};

test('actual progress template renders phases and honest pending-save counts', () => {
  const progress = {
    phase: 'updatingReports',
    elapsedMilliseconds: 8806,
    lastProgressAgoMilliseconds: 2100,
    mediaPrepared: 4462,
    countersPrepared: 40482,
    recordsProcessed: 44946,
    recordsTotal: 44946,
  };
  const text = textOf(syncProgress(progress));
  assert.match(text, /Updating reports/);
  assert.match(text, /8s\s+elapsed/);
  assert.match(text, /Last progress\s+2s ago/);
  assert.match(text, /4,462 media records/);
  assert.match(text, /40,482 counters prepared/);
  assert.match(text, /44,946 \/ 44,946 records processed in pending save/);
  assert.doesNotMatch(text, /saved|succeeded|complete|ETA|%/i);
  const reading = textOf(
    syncProgress({
      ...progress,
      phase: 'readingCounters',
      catalogRowsRead: 4462,
      counterRowsRead: 40482,
      pagesRead: 63,
      recordsTotal: null,
    }),
  );
  assert.match(reading, /Reading user counters/);
  assert.match(reading, /40,482 user-data entries/);
  assert.match(reading, /63 pages processed/);
  assert.doesNotMatch(reading, /counters prepared/);
});
