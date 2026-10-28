const path = require('path');
const { expect } = require('../../src/DavidHome.Lensarr/Frontend/node_modules/@playwright/test');

module.exports = async function verifyConnectionSettings(page, artifactPath) {
  let connections = [];
  const connectionsRoute = async route => {
    const response = await route.fetch();
    connections = await response.json();
    const jellyfin = connections.find(connection => connection.kind === 'jellyfin');
    connections.push(...['radarr', 'sonarr'].map(kind => ({ ...jellyfin,
      id: `fixture-${kind}`, kind, name: `${kind === 'radarr' ? 'Radarr' : 'Sonarr'} fixture`,
      baseUrl: `http://${kind}-fixture.test`, mediaServerConnectionId: jellyfin.id,
      hasSecret: true, enabled: false, libraryIds: [], storageRoots: [],
    })));
    await route.fulfill({ response, json: connections });
  };
  await page.route('**/api/v1/connections', connectionsRoute);
  try {
    await page.reload();
    await expect(page.getByRole('heading', { name: 'Platform connections', exact: true })).toBeVisible();
    await expect(page.locator('.connection-card')).toHaveCount(connections.length);
    await expect(page.getByRole('button', { name: 'Test connection', exact: true })).toHaveCount(0);
    await page.screenshot({ path: path.join(artifactPath, 'connection-settings-actions.png'), fullPage: true });

    for (const connection of connections) {
      const card = page.locator('.connection-card').filter({ has: page.getByRole('heading', { name: connection.name, exact: true }) });
      await card.getByRole('button', { name: 'Configure', exact: true }).click();
      const dialog = page.getByRole('dialog');
      await expect(dialog.getByLabel('Platform', { exact: true })).toHaveValue(connection.kind);
      await expect(dialog.getByLabel('Platform', { exact: true }).locator('option')).toHaveText(['Plex', 'Jellyfin', 'Tautulli', 'Seerr', 'Radarr', 'Sonarr']);
      await expect(dialog.getByLabel('Connection name', { exact: true })).toHaveValue(connection.name);
      await expect(dialog.getByLabel('Base URL', { exact: true })).toHaveValue(connection.baseUrl);
      await expect(dialog.getByRole('button', { name: 'Test & save connection', exact: true })).toBeVisible();
      if (!['plex', 'jellyfin'].includes(connection.kind)) {
        await expect(dialog.getByLabel('Associated media server', { exact: true })).toHaveValue(connection.mediaServerConnectionId || '');
      }
      if (connection.kind === 'jellyfin') {
        await expect(dialog.getByLabel('Platform', { exact: true }).locator('option:checked')).toHaveText('Jellyfin');
        await expect(dialog.getByRole('checkbox', { name: 'Import Jellyfin Playback Reporting history', exact: true })).toBeVisible();
        await expect(dialog.getByRole('button', { name: 'Sign in with Plex', exact: true })).toHaveCount(0);
        await page.screenshot({ path: path.join(artifactPath, 'connection-settings-jellyfin.png'), fullPage: true });
      }
      await dialog.getByRole('button', { name: 'Close dialog', exact: true }).click();
      await expect(dialog).not.toBeVisible();
    }
  } finally {
    await page.unroute('**/api/v1/connections', connectionsRoute);
    await page.reload();
    await expect(page.getByRole('heading', { name: 'Platform connections', exact: true })).toBeVisible();
  }
};
