const path = require('path');
const { expect } = require('../../src/DavidHome.Lensarr/Frontend/node_modules/@playwright/test');

module.exports = async function verifySyncStatus(page, artifactPath) {
  await page.getByRole('link', { name: 'Sync status', exact: true }).click();
  await expect(page.getByRole('heading', { name: 'Every import, accounted for', exact: true })).toBeVisible();
  await expect(page.getByText(/Import history is kept for 7 days/)).toBeVisible();
  await page.getByRole('button', { name: 'View latest import for Plex · Home', exact: true }).click();
  const detail = page.getByRole('region', { name: 'Import details', exact: true });
  await expect(detail.getByRole('heading', { name: 'Plex · Home import', exact: true })).toBeVisible();
  await expect(detail.getByText('Interstellar', { exact: true })).toBeVisible();
  await expect(detail.getByText('Alex Morgan', { exact: true })).toBeVisible();
  await expect(detail.getByText('Episodes', { exact: true }).locator('..').getByText('64', { exact: true })).toBeVisible();
  await page.getByRole('button', { name: 'Close import details', exact: true }).click();
  await page.getByLabel('Filter sync outcome', { exact: true }).selectOption('failed');
  const history = page.getByRole('region', { name: 'Import history', exact: true });
  await expect(history.getByRole('row')).toHaveCount(2);
  await history.getByRole('button', { name: /^View import Seerr / }).click();
  await expect(detail.getByText('Verify the Seerr API key in Settings, then retry the connection.', { exact: true })).toBeVisible();
  const technical = detail.getByRole('button', { name: 'Technical details', exact: true });
  await expect(technical).toHaveAttribute('aria-expanded', 'false');
  await expect(detail.getByLabel('Technical diagnostic transcript', { exact: true })).toHaveCount(0);
  await technical.focus();
  await technical.press('Enter');
  await expect(technical).toHaveAttribute('aria-expanded', 'true');
  const transcript = detail.getByLabel('Technical diagnostic transcript', { exact: true });
  await expect(transcript).toContainText('HTTP status: 401 (Unauthorized)');
  await expect(transcript).toContainText('Import ID:');
  await page.evaluate(() => Object.defineProperty(navigator, 'clipboard', { configurable: true, value: {
    writeText: async text => { window.__syncCopiedText = text; },
  } }));
  await detail.getByRole('button', { name: 'Copy details', exact: true }).click();
  await expect(detail.getByRole('status')).toContainText('Details copied.');
  expect(await page.evaluate(() => window.__syncCopiedText)).toContain('HTTP status: 401');
  await page.evaluate(() => Object.defineProperty(navigator, 'clipboard', { configurable: true, value: {
    writeText: async () => { throw new DOMException('Clipboard unavailable', 'NotAllowedError'); },
  } }));
  await detail.getByRole('button', { name: 'Copy details', exact: true }).click();
  await expect(detail.getByRole('status')).toContainText('Select the details below and copy them.');
  await expect(transcript).toBeFocused();
  expect(await page.evaluate(() => window.getSelection()?.toString())).toContain('HTTP status: 401');
  await technical.click();
  await technical.click();
  await page.screenshot({ path: path.join(artifactPath, 'sync-failure-technical-desktop.png'), fullPage: true });
  const initialTheme = await page.getByLabel('Theme', { exact: true }).inputValue();
  await page.getByLabel('Theme', { exact: true }).selectOption('dark');
  await page.setViewportSize({ width: 320, height: 844 });
  await expect(page.locator('.sidebar')).not.toBeInViewport();
  expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(320);
  await page.screenshot({ path: path.join(artifactPath, 'sync-failure-technical-mobile.png'), fullPage: true });
  await page.setViewportSize({ width: 1440, height: 1100 });
  await page.getByLabel('Theme', { exact: true }).selectOption(initialTheme);
  await page.screenshot({ path: path.join(artifactPath, 'sync-failure-guidance.png'), fullPage: true });
  await page.getByRole('button', { name: 'Close import details', exact: true }).click();
  const legacyDetails = async route => {
    const response = await route.fetch();
    const run = await response.json();
    await route.fulfill({ response, json: { ...run, technicalDetails: null } });
  };
  await page.route('**/api/v1/sync/runs/*', legacyDetails);
  try {
    await history.getByRole('button', { name: /^View import Seerr / }).click();
    await expect(technical).toHaveAttribute('aria-expanded', 'false');
    await technical.click();
    await expect(detail.getByText('Exception details were not recorded for this import. Retry the connection after updating to capture the cause.', { exact: true })).toBeVisible();
    await page.getByRole('button', { name: 'Close import details', exact: true }).click();
  } finally {
    await page.unroute('**/api/v1/sync/runs/*', legacyDetails);
  }
  await page.getByLabel('Filter sync connection', { exact: true }).selectOption('demo-plex');
  await expect(page.getByText('No matching imports', { exact: true })).toBeVisible();
  await page.getByLabel('Filter sync outcome', { exact: true }).selectOption('');
  await expect(history.getByRole('row')).toHaveCount(2);

  let mode = 'running';
  const detailedProgress = () => mode.startsWith('progress') ? {
    phase: mode === 'progress-reading' ? 'readingCounters' : 'updatingReports',
    elapsedMilliseconds: 8806, phaseElapsedMilliseconds: 1000, lastProgressAgoMilliseconds: 2000,
    lastProgressAt: '2026-11-14T23:00:00Z', catalogRowsRead: 4462, counterRowsRead: 40482, pagesRead: 63,
    mediaPrepared: 4462, countersPrepared: 40482, imagesProcessed: 866, imagesTotal: 866,
    recordsProcessed: 44946, recordsTotal: mode === 'progress-reading' ? null : 44946,
  } : null;
  const statusRoute = async route => {
    const response = await route.fetch();
    const status = await response.json();
    const importing = mode === 'running' || mode.startsWith('batch') || mode.startsWith('progress');
    await route.fulfill({ response, json: { ...status, syncRunning: importing, syncQueued: mode === 'queued' || mode.startsWith('batch'),
      syncProgress: detailedProgress(), activeConnection: importing ? 'Plex · Home' : null, syncFailureCount: mode === 'failed' ? 1 : 0 } });
  };
  const overviewRoute = async route => {
    const response = await route.fetch();
    const data = await response.json();
    const batch = mode.startsWith('batch');
    data.progress = detailedProgress();
    if (data.progress) data.activeConnectionId = 'demo-plex';
    data.running = mode === 'running' || batch || mode.startsWith('progress'); data.queued = mode === 'queued' || batch; data.allConnectionsQueued = mode === 'queued';
    data.queuedConnectionIds = [];
    const connection = data.connections.find(item => item.id === 'demo-plex');
    if (mode === 'running' || batch || mode.startsWith('progress')) connection.lastRun = { ...connection.lastRun, status: 'running', stage: 'reading', finishedAt: null };
    if (batch) {
      const jellyfin = data.connections.find(item => item.id === 'demo-jellyfin');
      jellyfin.lastRun = { ...jellyfin.lastRun, status: mode === 'batch-failed' ? 'failed' : 'succeeded' };
      const tautulli = data.connections.find(item => item.id === 'demo-tautulli');
      tautulli.lastRun = { ...tautulli.lastRun, status: 'queued', stage: 'queued', startedAt: null, finishedAt: null };
    }
    if (mode === 'failed') connection.lastRun = { ...connection.lastRun, status: 'failed', stage: 'reading', error: 'The provider rejected the credential or its permissions.',
      remediation: ["Sign in with the Plex server owner's account again, or replace the API token."] };
    await route.fulfill({ response, json: data });
  };
  await page.route('**/api/v1/status', statusRoute);
  await page.route('**/api/v1/sync?*', overviewRoute);
  try {
    await page.reload();
    await expect(page.locator('sync-activity')).toContainText('Importing Plex · Home…');
    await expect(page.getByText('Reading provider data', { exact: true })).toBeVisible();
    await page.screenshot({ path: path.join(artifactPath, 'sync-running-desktop.png'), fullPage: true });
    const card = name => page.locator('sync-connection-card').filter({ has: page.getByRole('heading', { name, exact: true }) });
    for (const outcome of ['succeeded', 'failed']) {
      mode = outcome === 'succeeded' ? 'batch' : 'batch-failed';
      await page.reload();
      await expect(page.locator('sync-activity')).toContainText('Importing Plex · Home…');
      await expect(card('Jellyfin · Home').locator('.tag')).toHaveText(outcome === 'succeeded' ? 'Succeeded' : 'Failed');
      await expect(card('Plex · Home').locator('.tag')).toHaveText('Importing');
      await expect(card('Tautulli').locator('.tag')).toHaveText('Queued');
      if (outcome === 'succeeded') {
        await page.screenshot({ path: path.join(artifactPath, 'sync-batch-independent-status.png'), fullPage: true });
      }
    }
    for (const phase of ['reading', 'reporting']) {
      mode = `progress-${phase}`;
      await page.reload();
      const label = phase === 'reading' ? 'Reading user counters' : 'Updating reports';
      await expect(page.locator('sync-activity')).toContainText(label);
      await expect(page.locator('sync-activity')).toContainText('8s elapsed');
      await expect(card('Plex · Home')).toContainText(label);
      await expect(card('Plex · Home')).toContainText('Last progress 2s ago');
      await expect(card('Plex · Home').locator('.tag')).toHaveText('Importing');
      if (phase === 'reading') {
        await expect(card('Plex · Home')).toContainText('40,482 user-data entries');
      } else {
        await expect(card('Plex · Home')).toContainText('44,946 / 44,946 records processed in pending save');
      }
    }
    mode = 'queued';
    await page.reload();
    await expect(page.locator('sync-activity')).toContainText('Import queued…');
    mode = 'failed';
    await page.reload();
    await expect(page.locator('sync-activity')).toContainText('1 connection needs attention');
    await expect(page.getByText("Sign in with the Plex server owner's account again, or replace the API token.", { exact: true })).toBeVisible();
    const theme = page.getByLabel('Theme', { exact: true });
    const previousTheme = await theme.inputValue();
    await theme.selectOption('dark');
    for (const width of [390, 320]) {
      await page.setViewportSize({ width, height: 844 });
      expect(await page.evaluate(() => document.body.scrollWidth)).toBeLessThanOrEqual(width);
    }
    await page.screenshot({ path: path.join(artifactPath, 'sync-status-dark-mobile.png'), fullPage: true });
    await theme.selectOption(previousTheme);
    await page.setViewportSize({ width: 1440, height: 1100 });
  } finally {
    await page.unroute('**/api/v1/status', statusRoute);
    await page.unroute('**/api/v1/sync?*', overviewRoute);
    await page.reload();
    await expect(page.getByRole('heading', { name: 'Every import, accounted for', exact: true })).toBeVisible();
  }
};
