const path = require('path');
const { expect } = require('../../src/DavidHome.Lensarr/Frontend/node_modules/@playwright/test');

module.exports = async function verifyConnectionActivation(page, artifactPath) {
  const originalTheme = await page.getByLabel('Theme', { exact: true }).inputValue();
  const template = (await (await page.request.get(new URL('/api/v1/connections', page.url()).toString())).json()).find(connection => connection.kind === 'jellyfin');
  const overview = await (await page.request.get(new URL('/api/v1/sync?pageSize=1', page.url()).toString())).json();
  const previousSync = template.lastSuccessfulSync;
  const completedAt = new Date().toISOString();
  const error = 'The provider rejected the credential or its permissions.';
  const fixtures = [
    { ...template, id: 'activation-active', name: 'Library server', error: null },
    { ...template, id: 'activation-disabled', name: 'Disabled server', enabled: false, error: null },
    { ...template, id: 'activation-failed', name: 'Server needing attention', error },
  ];
  let saved;
  let mode = 'idle';
  let demo = true;
  let queueFails = false;
  let disabledOnly = false;
  const queuedRequests = [];
  const connections = () => disabledOnly ? [fixtures[1]] : [...(saved ? [{ ...saved, error: mode === 'failed' ? error : null }] : []), ...fixtures];
  const sessionRoute = async route => {
    const response = await route.fetch();
    await route.fulfill({ response, json: { ...await response.json(), demo } });
  };
  const connectionsRoute = route => route.fulfill({ json: connections() });
  const saveRoute = async route => {
    if (route.request().method() !== 'PUT') return route.fallback();
    const { secret, ...connection } = route.request().postDataJSON();
    saved = { ...connection, hasSecret: true, lastSuccessfulSync: null, error: null };
    await route.fulfill({ json: saved });
  };
  const statusRoute = async route => {
    const response = await route.fetch();
    await route.fulfill({ response, json: { ...await response.json(),
      syncRunning: mode === 'running', syncQueued: mode === 'queued',
      activeConnection: mode === 'running' ? saved.name : null,
      lastSuccessfulSync: saved?.lastSuccessfulSync || previousSync,
      syncFailureCount: mode === 'failed' ? 2 : 1,
    } });
  };
  const overviewRoute = route => route.fulfill({ json: { ...overview,
    running: mode === 'running', queued: mode === 'queued',
    allConnectionsQueued: false, queuedConnectionIds: mode === 'queued' ? [saved.id] : [],
    activeConnectionId: mode === 'running' ? saved.id : null,
    connections: connections().map(connection => ({ ...connection,
      lastRun: saved && connection.id === saved.id && mode !== 'idle' ? {
        ...overview.connections.find(item => item.kind === 'jellyfin').lastRun,
        connectionId: saved.id, connectionName: saved.name,
        status: mode === 'succeeded' ? 'succeeded' : mode === 'failed' ? 'failed' : mode,
        stage: mode === 'running' ? 'reading' : mode === 'queued' ? 'queued' : 'completed',
      } : null,
    })),
  } });
  const queueRoute = async route => {
    if (route.request().method() !== 'POST') return route.fallback();
    queuedRequests.push(route.request().url());
    if (queueFails) {
      await route.fulfill({ status: 503, json: { error: 'The sync queue is unavailable. Try again.' } });
      return;
    }
    mode = 'queued';
    await route.fulfill({ status: 202, json: {} });
  };
  const routes = [
    ['**/api/v1/auth/session', sessionRoute],
    ['**/api/v1/connections', connectionsRoute],
    ['**/api/v1/connections/*', saveRoute],
    ['**/api/v1/status', statusRoute],
    ['**/api/v1/sync?*', overviewRoute],
    ['**/api/v1/sync/*', queueRoute],
  ];
  for (const [pattern, handler] of routes) await page.route(pattern, handler);
  try {
    await page.reload();
    await expect(page.getByRole('button', { name: 'Sync connection for Library server', exact: true })).toBeDisabled();
    await expect(page.getByRole('button', { name: 'Sync all enabled connections', exact: true })).toBeDisabled();
    demo = false;
    await page.reload();
    await page.getByRole('button', { name: 'Add connection', exact: true }).click();
    const dialog = page.getByRole('dialog');
    await dialog.getByLabel('Platform', { exact: true }).selectOption('jellyfin');
    await dialog.getByLabel('Connection name', { exact: true }).fill('Family room Jellyfin');
    await dialog.getByLabel('Base URL', { exact: true }).fill('http://jellyfin.example.test/a/long/reverse/proxy/path');
    await dialog.getByLabel('API token or key', { exact: true }).fill('fixture-key');
    await expect(dialog.getByText('Saving checks your connection.', { exact: false })).toBeVisible();
    await dialog.getByRole('button', { name: 'Test & save connection', exact: true }).click();
    await expect(dialog).not.toBeVisible();
    const card = page.locator('.connection-card').filter({ has: page.getByRole('heading', { name: 'Family room Jellyfin', exact: true }) });
    const sync = card.getByRole('button', { name: 'Sync connection for Family room Jellyfin', exact: true });
    await expect(card.locator('.tag')).toHaveText('Sync required');
    await expect(card.getByText('Finish setup with a sync', { exact: true })).toBeVisible();
    await expect(card.getByText('Your connection is saved. Choose Sync connection to import its data and make it Active.', { exact: true })).toBeVisible();
    await expect(sync).toBeEnabled();
    await expect(page.locator('.connection-card').filter({ hasText: 'Disabled server' })).toContainText('turn on Enable this connection');
    await expect(page.locator('.connection-card').filter({ hasText: 'Server needing attention' })).toContainText('Sync needs attention');
    await page.getByLabel('Theme', { exact: true }).selectOption('light');
    await page.screenshot({ path: path.join(artifactPath, 'connection-activation-desktop.png'), fullPage: true });
    await page.getByLabel('Theme', { exact: true }).selectOption('dark');
    await page.setViewportSize({ width: 320, height: 844 });
    expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(320);
    await sync.scrollIntoViewIfNeeded();
    await expect(sync).toBeInViewport();
    await page.screenshot({ path: path.join(artifactPath, 'connection-activation-mobile.png'), fullPage: true });
    await page.setViewportSize({ width: 1440, height: 1100 });
    await page.getByLabel('Theme', { exact: true }).selectOption(originalTheme);

    queueFails = true;
    await sync.click();
    await expect(page.getByRole('alert')).toContainText('The sync queue is unavailable. Try again.');
    await expect(sync).toBeEnabled();
    await expect(card.locator('.tag')).toHaveText('Sync required');
    queueFails = false;
    await sync.focus();
    await page.keyboard.press('Enter');
    await expect(card.locator('.tag')).toHaveText('Queued');
    await expect(card).toContainText('Waiting to import');
    await expect(sync).toBeDisabled();
    await expect(page.getByRole('button', { name: 'Sync all enabled connections', exact: true })).toBeDisabled();
    expect(queuedRequests).toHaveLength(2);
    expect(queuedRequests[1]).toMatch(new RegExp(`/api/v1/sync/${saved.id}$`));

    mode = 'running';
    await expect(card.locator('.tag')).toHaveText('Importing', { timeout: 12000 });
    await expect(card).toContainText('Reading provider data.');
    saved.lastSuccessfulSync = completedAt;
    mode = 'succeeded';
    await expect(card.locator('.tag')).toHaveText('Active', { timeout: 12000 });
    await expect(card.locator('.connection-guidance')).toHaveCount(0);
    await expect(sync).toBeEnabled();

    await sync.click();
    await expect(card.locator('.tag')).toHaveText('Queued');
    const terminalStatus = page.waitForResponse(async response => {
      if (new URL(response.url()).pathname !== '/api/v1/status' || !response.ok()) return false;
      const status = await response.json();
      return !status.syncRunning && !status.syncQueued && status.syncFailureCount === 2;
    }, { timeout: 12000 });
    const terminalOverview = page.waitForResponse(async response => {
      const url = new URL(response.url());
      if (url.pathname !== '/api/v1/sync' || !response.ok()) return false;
      const result = await response.json();
      return !result.running && !result.queued &&
        result.connections.some(connection => connection.id === saved.id && connection.lastRun?.status === 'failed');
    }, { timeout: 12000 });
    mode = 'failed';
    await Promise.all([terminalStatus, terminalOverview]);
    await expect(card.locator('.tag')).toHaveText('Failed', { timeout: 12000 });
    await expect(card).toContainText('Sync needs attention');
    await expect(card.getByRole('button', { name: 'Retry sync for Family room Jellyfin', exact: true })).toBeEnabled();
    await card.getByRole('link', { name: 'View sync status', exact: true }).click();
    await expect(page.getByRole('heading', { name: 'Every import, accounted for', exact: true })).toBeVisible();
    await page.goto(new URL('/#settings', page.url()).toString());
    disabledOnly = true;
    await page.reload();
    await expect(page.locator('.connection-card')).toHaveCount(1);
    await expect(page.getByRole('button', { name: 'Sync all enabled connections', exact: true })).toBeDisabled();
  } finally {
    for (const [pattern, handler] of routes) await page.unroute(pattern, handler);
    await page.setViewportSize({ width: 1440, height: 1100 });
    await page.reload();
    await expect(page.getByRole('heading', { name: 'Platform connections', exact: true })).toBeVisible();
    await page.getByLabel('Theme', { exact: true }).selectOption(originalTheme);
  }
};
