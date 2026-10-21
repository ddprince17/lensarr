const assert = require('node:assert/strict');
const path = require('node:path');
const { test } = require('node:test');
const loadTypeScript = require('./load-typescript.cjs');
const { DashboardController } = loadTypeScript(
  path.resolve(__dirname, '../src/controllers/dashboard-controller.ts'),
);

for (const period of ['', '?days=30']) {
  test(`overview loads its summary with one request for period ${period || 'all'}`, async (t) => {
    const requests = [];
    const dashboard = { cleanupSummary: { eligibleTitles: 12, estimatedBytes: 12345 } };
    t.mock.method(globalThis, 'fetch', async (url, options) => {
      requests.push({ url, method: options.method });
      return {
        ok: true,
        status: 200,
        async text() {
          return JSON.stringify(dashboard);
        },
      };
    });
    const controller = new DashboardController(
      { period, admin: true, requestUpdate() {}, addController() {} },
      {},
    );

    await controller.load();

    assert.deepEqual(requests, [{ url: `/api/v1/dashboard${period}`, method: 'GET' }]);
    assert.deepEqual(controller.state.dashboard, dashboard);
  });
}
