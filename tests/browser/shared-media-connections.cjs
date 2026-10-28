const path = require('path');
const { expect } = require('../../src/DavidHome.MediaLibrary.Reporting/Frontend/node_modules/@playwright/test');

module.exports = async function verifySharedMediaConnections(page, artifactPath) {
  const origin = new URL(page.url()).origin;
  const viewport = page.viewportSize();
  let connections = (await (await page.request.get(origin + '/api/v1/connections')).json())
    .map(connection => ({ ...connection, storageRoots: [], sharedMediaGroupId: null, hasSecret: true }));
  const plex = connections.find(connection => connection.kind === 'plex');
  const jellyfin = connections.find(connection => connection.kind === 'jellyfin');
  const saves = [];
  const sessionRoute = async route => {
    const response = await route.fetch();
    await route.fulfill({ response, json: { ...await response.json(), demo: false } });
  };
  const connectionsRoute = route => route.fulfill({ json: connections });
  const save = async route => {
    const id = new URL(route.request().url()).pathname.split('/').at(-1);
    const input = route.request().postDataJSON();
    saves.push({ id, input });
    const members = [id, ...input.sharedMediaConnectionIds];
    connections = connections.map(connection => ({ ...connection,
      sharedMediaGroupId: members.length > 1 && members.includes(connection.id) ? 'reviewed-files' : null }));
    await route.fulfill({ json: connections.find(connection => connection.id === id) });
  };
  const dialog = page.getByRole('dialog');
  const sharing = dialog.locator('connection-media-sharing');
  const picker = sharing.getByRole('combobox', { name: 'Find a connection to link', exact: true });
  const options = sharing.getByRole('listbox', { name: 'Connections sharing media', exact: true });
  const card = connection => page.locator('.connection-card').filter({ has: page.getByRole('heading', { name: connection.name, exact: true }) });
  const expectPopupInDialog = async () => {
    await expect(async () => {
      const popup = await options.boundingBox(), bounds = await dialog.boundingBox();
      expect(popup.y).toBeGreaterThanOrEqual(bounds.y);
      expect(popup.y + popup.height).toBeLessThanOrEqual(bounds.y + bounds.height);
    }).toPass({ timeout: 3000 });
  };
  await page.route('**/api/v1/auth/session', sessionRoute);
  await page.route('**/api/v1/connections', connectionsRoute);
  await page.route(`**/api/v1/connections/${plex.id}`, save);
  await page.route(`**/api/v1/connections/${jellyfin.id}`, save);
  try {
    await page.goto(origin + '/#settings'); await page.reload();
    await card(plex).getByRole('button', { name: 'Configure', exact: true }).click();
    await expect(sharing.getByRole('heading', { name: 'Shared media connections', exact: true })).toBeVisible();
    await expect(dialog.locator('.advanced-media-paths')).not.toHaveAttribute('open');
    await sharing.getByRole('button', { name: 'Show connections to link', exact: true }).click();
    await expect(options.getByRole('option')).toHaveCount(1);
    await expectPopupInDialog();
    await picker.press('Escape');
    await expect(options).not.toBeVisible();
    await expect(dialog).toBeVisible();
    await picker.fill('nothing-matches');
    await expect(options).toContainText('No matching connections');
    await expect(sharing.getByRole('button', { name: 'Link', exact: true })).toBeDisabled();
    await sharing.getByRole('button', { name: 'Show connections to link', exact: true }).click();
    await expect(options.getByRole('option')).toHaveCount(1);
    await picker.fill('jellyfin');
    await picker.press('ArrowDown'); await picker.press('Enter');
    await expect(sharing.getByRole('button', { name: 'Link', exact: true })).toBeEnabled();
    expect(saves).toHaveLength(0);
    await sharing.getByRole('button', { name: 'Link', exact: true }).click();
    await expect(sharing.locator('.shared-media-row')).toHaveCount(1);
    expect(saves).toHaveLength(0);
    await sharing.locator('.shared-media-section').scrollIntoViewIfNeeded();
    await page.screenshot({ path: path.join(artifactPath, 'shared-media-link.png'), animations: 'disabled' });
    await dialog.getByRole('button', { name: 'Test & save connection', exact: true }).click();
    await expect(dialog).not.toBeVisible();
    expect(saves[0].input.sharedMediaConnectionIds).toEqual([jellyfin.id]);
    await expect(card(plex)).toContainText('Shared media with ' + jellyfin.name);
    await expect(card(jellyfin)).toContainText('Shared media with ' + plex.name);

    await page.getByLabel('Theme', { exact: true }).selectOption('dark');
    await card(jellyfin).getByRole('button', { name: 'Configure', exact: true }).click();
    await expect(sharing.locator('.shared-media-row')).toContainText(plex.name);
    await sharing.getByRole('button', { name: `Remove shared-media link to ${plex.name}`, exact: true }).click();
    await expect(sharing.locator('.shared-media-row')).toHaveCount(0);
    await sharing.getByRole('button', { name: 'Show connections to link', exact: true }).click();
    await expect(options.getByRole('option')).toContainText(plex.name);
    await expectPopupInDialog();
    await page.setViewportSize({ width: 320, height: 844 });
    await picker.evaluate(element => element.scrollIntoView({ block: 'center' }));
    await expectPopupInDialog();
    await expect(async () => {
      const input = await picker.boundingBox(), bounds = await dialog.boundingBox();
      expect(input.y).toBeGreaterThanOrEqual(bounds.y);
      expect(input.y + input.height).toBeLessThanOrEqual(bounds.y + bounds.height);
    }).toPass({ timeout: 3000 });
    expect(await dialog.evaluate(element => element.scrollWidth <= element.clientWidth)).toBe(true);
    await page.screenshot({ path: path.join(artifactPath, 'shared-media-picker-mobile.png'), animations: 'disabled' });
    await picker.press('Escape');
    await dialog.getByRole('button', { name: 'Test & save connection', exact: true }).click();
    await expect(dialog).not.toBeVisible();
    expect(saves[1].input.sharedMediaConnectionIds).toEqual([]);
    await expect(card(plex)).not.toContainText('Shared media with');
    await expect(card(jellyfin)).not.toContainText('Shared media with');
  } finally {
    await page.unroute('**/api/v1/auth/session', sessionRoute);
    await page.unroute('**/api/v1/connections', connectionsRoute);
    await page.unroute(`**/api/v1/connections/${plex.id}`, save);
    await page.unroute(`**/api/v1/connections/${jellyfin.id}`, save);
    await page.setViewportSize(viewport);
    await page.reload();
    await page.getByLabel('Theme', { exact: true }).selectOption('system');
  }
};
