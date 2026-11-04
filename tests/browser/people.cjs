const path = require('path');
const { expect } = require('../../src/DavidHome.Lensarr/Frontend/node_modules/@playwright/test');

module.exports = async function verifyPeople(page, artifactPath) {
  const origin = new URL(page.url()).origin;
  const originalUrl = page.url();
  const template = (await (await page.request.get(origin + '/api/v1/people')).json()).items[0];
  const time = hours => ({ hours, knownHours: hours * .4, estimatedHours: hours * .6, estimatedPlays: 15,
    activityEstimatedHours: null, activityEstimatedPlays: 0, missingDurationPlays: 0,
    source: 'Measured sessions and runtime estimates', plexAllTimeHours: null });
  const people = Array.from({ length: 30 }, (_, index) => ({ ...template,
    id: `browse-person-${index}`, name: `Viewer ${String(index).padStart(2, '0')}`, email: `viewer${index}@example.test`,
    watchHours: index === 29 ? null : 30 - index, watchTime: index === 29 ? { ...time(0), hours: null, estimatedPlays: 0 } : time(30 - index),
    recordedPlays: index === 29 ? 0 : 25, uniqueTitles: index === 29 ? 0 : 4,
    accounts: [
      { ...template.accounts[0], id: `plex-${index}`, connectionId: 'plex', provider: 'plex', name: `account-user-${index}` },
      ...(index % 2 ? [{ ...template.accounts[0], id: `jf-${index}`, connectionId: 'jf', provider: 'jellyfin' }] : [])
    ] }));
  let hold = false, fail = false, release;
  const gate = new Promise(resolve => { release = resolve; });
  const browse = async route => {
    const query = new URL(route.request().url()).searchParams;
    const search = (query.get('search') || '').trim().toLowerCase();
    let matches = people.filter(person => !search || [person.name, person.email, ...person.accounts.map(account => account.name)].some(value => value?.toLowerCase().includes(search)));
    if (query.get('platform')) matches = matches.filter(person => person.accounts.some(account => account.provider === query.get('platform')));
    if (query.get('activity') === 'inactive') matches = matches.filter(person => !person.recordedPlays);
    if (query.get('activity') === 'active') matches = matches.filter(person => person.recordedPlays);
    if (query.get('sort') === 'name') matches.sort((a, b) => a.name.localeCompare(b.name));
    const pageSize = Number(query.get('pageSize') || 24);
    const offset = Number(query.get('cursor') || 0);
    await route.fulfill({ json: { items: matches.slice(offset, offset + pageSize), hasMore: offset + pageSize < matches.length,
      nextCursor: offset + pageSize < matches.length ? String(offset + pageSize) : null, pageSize, platforms: ['plex', 'jellyfin'] } });
  };
  const activity = async route => {
    if (hold) await gate;
    if (fail) return route.fulfill({ status: 503, json: { error: 'Activity temporarily unavailable.' } });
    const url = new URL(route.request().url());
    const person = people.find(person => url.pathname.includes('/' + person.id + '/'));
    const offset = Number(url.searchParams.get('cursor') || 0);
    const size = Number(url.searchParams.get('pageSize') || 24);
    const hours = person.watchHours || 0;
    let items = Array.from({ length: 25 }, (_, index) => ({ id: `watch-${index}`, title: index === 0 ? 'The crossing' : `Movie ${index + 1}`, seriesTitle: index === 0 ? 'Harbor' : null,
      kind: index === 0 || index === 24 ? 'episode' : 'movie', seasonNumber: index === 0 ? 2 : null, episodeNumber: index === 0 ? 3 : null,
      progressPercent: index === 0 ? 25 : null,
      startedAt: index === 24 ? '2023-03-01T12:00:00Z' : new Date(Date.now() - index * 3600000).toISOString(), mediaServer: index < 15 ? 'plex' : 'jellyfin',
      provider: index < 15 ? 'plex' : 'jellyfin', evidence: index < 15 ? 'nativeHistory' : 'detailedSession', qualified: index >= 15,
      watchTime: { ...time(hours / 25), estimatedPlays: index < 15 ? 1 : 0 } }));
    if (url.searchParams.has('days')) items = items.filter(item => Date.parse(item.startedAt) >= Date.now() - Number(url.searchParams.get('days')) * 86400000);
    const sources = [{ connectionId: 'plex', name: 'Home Plex', provider: 'plex', evidenceProviders: ['plex', 'tautulli'], recordedPlays: 15,
      watchTime: { ...time(hours), hours: hours * .6, knownHours: null, plexAllTimeHours: 100, plexAllTimeMovieHours: 60, plexAllTimeSeriesHours: 40, plexUpdatedAt: new Date().toISOString() }, lastSuccessfulSync: new Date().toISOString(), needsAttention: false },
      { connectionId: 'jf', name: 'Home Jellyfin', provider: 'jellyfin', evidenceProviders: ['jellyfin'], recordedPlays: 10,
        watchTime: { ...time(hours), hours: hours * .4, knownHours: hours * .4, estimatedPlays: 0, estimatedHours: null }, lastSuccessfulSync: new Date().toISOString(), needsAttention: false }];
    await route.fulfill({ json: { person: { ...person, accounts: [...person.accounts,
      { ...template.accounts[0], id: 'seerr', connectionId: 'seerr', provider: 'seerr', name: 'Requester' }] },
      activity: { items: items.slice(offset, offset + size), hasMore: offset + size < items.length, nextCursor: offset + size < items.length ? String(offset + size) : null, pageSize: size }, sources, requestCounts: { seerr: 3 } } }).catch(() => {});
  };
  await page.route('**/api/v1/people/browse?*', browse);
  await page.route('**/api/v1/people/*/activity?*', activity);
  try {
    await page.goto(origin + '/#people'); await page.reload();
    const cards = page.locator('people-page .person-card');
    await expect(cards).toHaveCount(24);
    await expect(cards.first()).not.toContainText('Plex watch time');
    const fontSizes = await cards.first().locator('.person-stats strong').evaluateAll(elements => elements.map(element => getComputedStyle(element.firstElementChild || element).fontSize));
    expect(new Set(fontSizes).size).toBe(1);
    const paging = page.getByRole('navigation', { name: 'People pages', exact: true });
    await paging.getByRole('button', { name: 'Next', exact: true }).click();
    await expect(cards.first()).toContainText('Viewer 24');
    await page.getByLabel('People per page', { exact: true }).selectOption('24');
    await expect(cards).toHaveCount(24); await expect(cards.first()).toContainText('Viewer 00');
    await page.getByLabel('People per page', { exact: true }).selectOption('12');
    await page.getByLabel('Search people', { exact: true }).fill('account-user-27');
    await expect(cards).toHaveCount(1); await expect(cards.first()).toContainText('Viewer 27');
    await page.getByLabel('Filter people by platform', { exact: true }).selectOption('jellyfin');
    await expect(cards).toHaveCount(1);
    await page.getByRole('button', { name: 'Clear filters', exact: true }).click();
    await page.getByLabel('Filter people by activity', { exact: true }).selectOption('inactive');
    await expect(cards).toHaveCount(1); await expect(cards.first()).toContainText('Viewer 29');
    await page.getByRole('button', { name: 'Clear filters', exact: true }).click();
    await expect(cards).toHaveCount(12);
    await page.getByLabel('Search people', { exact: true }).fill('no matches');
    await expect(page.getByText('No matching people', { exact: true })).toBeVisible();
    await page.getByRole('button', { name: 'Clear filters', exact: true }).click();
    await expect(cards).toHaveCount(12);
    await page.screenshot({ path: path.join(artifactPath, 'people-compact-desktop.png'), fullPage: true });

    const dialog = page.getByRole('dialog');
    hold = true;
    await cards.first().getByRole('button', { name: 'View activity', exact: true }).click();
    await expect(dialog.getByText('Loading activity…', { exact: true })).toBeVisible();
    await page.getByRole('button', { name: 'Close dialog', exact: true }).click(); await expect(dialog).not.toBeVisible();
    hold = false; release();
    fail = true; await cards.first().getByRole('button', { name: 'View activity', exact: true }).click();
    await expect(dialog).toContainText('Activity temporarily unavailable.');
    fail = false; await dialog.getByRole('button', { name: 'Retry activity', exact: true }).click();
    await expect(dialog.locator('tbody tr')).toHaveCount(24);
    await expect(dialog.getByLabel('Activity period', { exact: true })).toHaveValue('');
    await expect(dialog.locator('tbody tr').first()).toContainText('Season 2 · Episode 3');
    await expect(dialog.locator('tbody tr').first()).toContainText('Reported progress: 25%');
    await dialog.getByRole('button', { name: 'Next', exact: true }).click();
    await expect(dialog.locator('tbody tr')).toHaveCount(1);
    await expect(dialog.locator('tbody tr')).toContainText('2023');
    await expect(dialog.locator('tbody tr')).toContainText('Season not provided · Episode number not provided');
    await expect(dialog.locator('tbody tr')).toContainText('Progress not reported');
    await page.screenshot({ path: path.join(artifactPath, 'people-watch-history-2023-desktop.png') });
    await dialog.getByLabel('Activity period', { exact: true }).selectOption('90');
    await expect(dialog.locator('tbody tr')).toHaveCount(24);
    await expect(dialog.getByRole('button', { name: 'Next', exact: true })).toBeDisabled();
    await expect(dialog.locator('.listing-page')).toHaveText('Page 1');
    await dialog.getByLabel('Activity period', { exact: true }).selectOption('');
    await expect(dialog.getByRole('button', { name: 'Next', exact: true })).toBeEnabled();
    await dialog.getByRole('button', { name: 'Sources & calculations', exact: true }).click();
    await expect(dialog.locator('.watch-source')).toHaveCount(2);
    await dialog.locator('.server-dashboard-total > summary').click();
    await expect(dialog).toContainText('all time and all server libraries');
    const jellyfin = dialog.getByRole('region', { name: 'Home Jellyfin', exact: true });
    await expect(jellyfin).toContainText('Imported playback history: Jellyfin');
    await expect(jellyfin.locator('.server-dashboard-total')).toHaveCount(0);
    await expect(dialog).not.toContainText('Unavailable in this connection');
    await page.screenshot({ path: path.join(artifactPath, 'people-source-details.png'), fullPage: true });
    await dialog.getByRole('button', { name: 'Linked accounts', exact: true }).click();
    await expect(dialog).toContainText('3 retained requests');
    await page.keyboard.press('Escape'); await expect(dialog).not.toBeVisible();
    await expect(cards.first().getByRole('button', { name: 'View activity', exact: true })).toBeFocused();
    await page.setViewportSize({ width: 390, height: 844 });
    await expect(cards.first()).toBeVisible();
    expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(true);
    await page.screenshot({ path: path.join(artifactPath, 'people-compact-mobile.png'), fullPage: true });
    await cards.first().getByRole('button', { name: 'View activity', exact: true }).click();
    await expect(dialog.getByLabel('Activity period', { exact: true })).toHaveValue('');
    await expect(dialog.locator('tbody tr').first()).toContainText('Season 2 · Episode 3');
    expect(await dialog.evaluate(element => element.scrollWidth <= element.clientWidth)).toBe(true);
    const factsFit = async () => {
      expect(await dialog.locator('tbody tr').first().locator('td').evaluateAll(cells => cells.every(cell => {
        const bounds = cell.getBoundingClientRect();
        const container = cell.closest('.table-wrap').getBoundingClientRect();
        return bounds.left >= container.left && bounds.right <= container.right && cell.scrollWidth <= cell.clientWidth;
      }))).toBe(true);
    };
    await factsFit();
    await expect(dialog.locator('tbody tr').first().locator('[data-label="Platform"]')).toContainText('Plex');
    await expect(dialog.locator('tbody tr').first().locator('[data-label="Watch time"]')).toContainText('hrs');
    await page.screenshot({ path: path.join(artifactPath, 'people-watch-history-mobile.png') });
    await dialog.getByRole('button', { name: 'Next', exact: true }).click();
    await expect(dialog.locator('tbody tr')).toHaveCount(1);
    await expect(dialog.locator('tbody tr')).toContainText('2023');
    await factsFit();
    await page.screenshot({ path: path.join(artifactPath, 'people-watch-history-2023-mobile.png') });
    await dialog.getByRole('button', { name: 'Sources & calculations', exact: true }).click();
    await expect(dialog.locator('.watch-source')).toHaveCount(2);
    const bounds = await dialog.boundingBox(); expect(bounds.x).toBeGreaterThanOrEqual(0); expect(bounds.x + bounds.width).toBeLessThanOrEqual(390);
    await page.evaluate(() => { document.documentElement.dataset.theme = 'dark'; });
    await page.screenshot({ path: path.join(artifactPath, 'people-activity-mobile-dark.png') });
    await page.keyboard.press('Escape');
  } finally {
    release(); await page.unroute('**/api/v1/people/browse?*', browse); await page.unroute('**/api/v1/people/*/activity?*', activity);
    await page.setViewportSize({ width: 1440, height: 1000 }); await page.goto(originalUrl); await page.reload();
  }
};
