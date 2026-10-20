const path = require('path');
const { expect } = require('../../src/DavidHome.MediaLibrary.Reporting/Frontend/node_modules/@playwright/test');

module.exports = async function verifyPlexSetup(page, artifactPath) {
  const context = page.context();
  const saved = [];
  const cancelled = [];
  let submitted;
  let outcome = 'ready';
  const sessionRoute = async route => {
    const response = await route.fetch();
    await route.fulfill({ response, json: { ...await response.json(), demo: false } });
  };
  const connectionsRoute = async route => {
    const response = await route.fetch();
    await route.fulfill({ response, json: [...await response.json(),
      { id: 'reserved-plex', kind: 'plex', name: 'Plex', baseUrl: 'http://reserved.test', enabled: false },
      { id: 'reserved-plex-2', kind: 'plex', name: 'plex 2', baseUrl: 'http://reserved-2.test', enabled: false },
      ...saved] });
  };
  const setupRoute = async route => {
    const request = route.request();
    if (request.method() === 'DELETE') {
      cancelled.push(request.url());
      await route.fulfill({ status: 204 });
    } else if (request.url().endsWith('/status')) {
      await route.fulfill({ status: outcome === 'expired' ? 410 : 200, json: outcome === 'expired'
        ? { error: 'Plex sign-in expired. Start sign-in again.' }
        : { state: 'ready', expiresAt: new Date(Date.now() + 600000).toISOString(), servers: outcome === 'empty' ? [] : [
          { id: 'home-nas', name: 'Home NAS', connections: [{ uri: 'https://nas.test:32400', local: true, relay: false }] },
          { id: 'other-nas', name: 'Other NAS', connections: [{ uri: 'https://other.test:32400', local: false, relay: false }] },
        ] } });
    } else if (request.url().endsWith('/server')) {
      expect(request.postDataJSON()).toEqual({ serverId: 'home-nas' });
      await route.fulfill({ json: { baseUrl: 'https://nas.test:32400', libraries: [{ id: '1', name: 'Movies', type: 'movie' }] } });
    } else {
      expect(request.postDataJSON().connectionId).toMatch(/^[a-f0-9]{32}$/);
      await route.fulfill({ json: { id: 'setup-attempt', authorizationUrl: 'https://app.plex.tv/auth#?clientID=fixture&code=fixture', expiresAt: new Date(Date.now() + 600000).toISOString() } });
    }
  };
  const saveRoute = async route => {
    submitted = route.request().postDataJSON();
    const { plexSetupId, plexServerId, secret, ...connection } = submitted;
    saved.push({ ...connection, name: connection.name || 'Plex 3', hasSecret: true });
    await route.fulfill({ json: saved.at(-1) });
  };
  const plexPageRoute = route => route.fulfill({ contentType: 'text/html', body: '<title>Plex sign-in fixture</title>' });

  await page.route('**/api/v1/auth/session', sessionRoute);
  await page.route('**/api/v1/connections', connectionsRoute);
  await page.route('**/api/v1/connections/plex/setup{,/**}', setupRoute);
  await page.route('**/api/v1/connections/*', route => route.request().method() === 'PUT' ? saveRoute(route) : route.fallback());
  await context.route('https://app.plex.tv/**', plexPageRoute);
  try {
    await page.reload();
    await page.getByRole('button', { name: 'Add connection', exact: true }).click();
    const estimates = page.getByRole('checkbox', { name: 'Estimate watch hours from recorded plays', exact: true });
    await expect(estimates).not.toBeChecked();
    await estimates.check();
    const name = page.getByLabel('Connection name', { exact: true });
    await expect(name).toHaveAttribute('placeholder', 'Plex 3');
    await expect(name).not.toHaveAttribute('required');
    await name.fill('Family library');
    await page.getByLabel('Platform', { exact: true }).selectOption('jellyfin');
    await expect(estimates).not.toBeVisible();
    await expect(name).toHaveValue('Family library');
    await name.clear();
    await expect(name).toHaveAttribute('placeholder', 'Jellyfin');
    await page.getByLabel('Platform', { exact: true }).selectOption('plex');
    await expect(estimates).not.toBeChecked();
    await estimates.check();
    await expect(name).toHaveAttribute('placeholder', 'Plex 3');
    await page.getByRole('button', { name: 'Sign in with Plex', exact: true }).click();
    await expect(page.getByLabel('Plex server', { exact: true })).toBeVisible();
    await page.getByLabel('Plex server', { exact: true }).selectOption('home-nas');
    await expect(page.getByLabel('Base URL', { exact: true })).toHaveValue('https://nas.test:32400');
    await expect(page.getByRole('button', { name: 'Movies · 1', exact: true })).toBeVisible();
    await expect(page.getByLabel('API token or key', { exact: true })).not.toBeVisible();
    await page.screenshot({ path: path.join(artifactPath, 'plex-guided-setup.png'), fullPage: true });
    await page.getByRole('button', { name: 'Test & save connection', exact: true }).click();
    await expect(page.getByRole('dialog')).not.toBeVisible();
    await expect(page.getByRole('heading', { name: 'Plex 3', exact: true })).toBeVisible();
    expect(submitted.plexSetupId).toBe('setup-attempt');
    expect(submitted.plexServerId).toBe('home-nas');
    expect(submitted.name).toBe('');
    expect(submitted.secret).toBe('');
    expect(submitted.estimateWatchTime).toBe(true);
    expect(JSON.stringify(submitted)).not.toMatch(/authToken|accessToken/);
    await page.locator('.connection-card').filter({ has: page.getByRole('heading', { name: 'Plex 3', exact: true }) })
      .getByRole('button', { name: 'Configure', exact: true }).click();
    await expect(estimates).toBeChecked();
    await page.getByRole('button', { name: 'Close dialog', exact: true }).click();

    outcome = 'empty';
    await page.getByRole('button', { name: 'Add connection', exact: true }).click();
    await page.getByRole('button', { name: 'Sign in with Plex', exact: true }).click();
    await expect(page.getByText(/No owned media servers were found/)).toBeVisible();
    await page.getByRole('button', { name: 'Use manual setup', exact: true }).click();
    await expect(page.getByLabel('API token or key', { exact: true })).toBeVisible();
    await expect.poll(() => cancelled.length).toBeGreaterThan(0);

    outcome = 'expired';
    await page.getByRole('button', { name: 'Sign in with Plex', exact: true }).click();
    await expect(page.getByRole('alert')).toContainText('Plex sign-in expired');
    await page.getByRole('button', { name: 'Close dialog', exact: true }).click();
  } finally {
    await page.unroute('**/api/v1/auth/session', sessionRoute);
    await page.unroute('**/api/v1/connections', connectionsRoute);
    await page.unroute('**/api/v1/connections/plex/setup{,/**}', setupRoute);
    await page.unroute('**/api/v1/connections/*');
    await context.unroute('https://app.plex.tv/**', plexPageRoute);
    await page.reload();
    await expect(page.getByRole('heading', { name: 'Platform connections', exact: true })).toBeVisible();
  }
};
