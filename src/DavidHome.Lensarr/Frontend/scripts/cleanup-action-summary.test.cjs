const assert = require('node:assert/strict');
const path = require('node:path');
const { test } = require('node:test');
const loadTypeScript = require('./load-typescript.cjs');
const { cleanupActionSummary } = loadTypeScript(
  path.resolve(__dirname, '../src/utils/cleanup-action-summary.ts'),
);

const action = (overrides = {}) => ({
  kind: 'unmonitor',
  fileCount: 0,
  affectedSourceCount: 1,
  monitoringEpisodeCount: 0,
  episodeMonitoring: null,
  ...overrides,
});

test('whole-title movie and whole-series actions do not claim zero episode operations', () => {
  assert.equal(cleanupActionSummary(action()), 'Unmonitor whole title');
  assert.equal(cleanupActionSummary(action({ sourceItemId: 'series-1' })), 'Unmonitor whole title');
});

test('finite season and episode actions use the explicit exact-episode count', () => {
  const finite = { episodeIds: [1, 2, 3] };
  assert.equal(
    cleanupActionSummary(action({ episodeMonitoring: finite, monitoringEpisodeCount: 3 })),
    'Unmonitor 3 exact episodes',
  );
  assert.equal(
    cleanupActionSummary(action({ episodeMonitoring: finite, monitoringEpisodeCount: 1 })),
    'Unmonitor 1 exact episode',
  );
});

test('missing scope or finite count stays explicit instead of fabricating an operation count', () => {
  assert.equal(
    cleanupActionSummary(
      action({ episodeMonitoring: { episodeIds: [] }, monitoringEpisodeCount: undefined }),
    ),
    'Unmonitor exact episodes (count unavailable)',
  );
  assert.equal(
    cleanupActionSummary(action({ episodeMonitoring: undefined })),
    'Unmonitor scope unavailable',
  );
});

test('file deletion summary remains separate from provider unmonitoring', () => {
  assert.equal(
    cleanupActionSummary(action({ kind: 'delete', fileCount: 1 })),
    'Delete 1 reviewed file',
  );
});
