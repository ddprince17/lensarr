const cancelSafeRoute = require('./cancel-safe-route.cjs');
const path = require('path');
const { expect } = require('../../src/DavidHome.MediaLibrary.Reporting/Frontend/node_modules/@playwright/test');

module.exports = async function verifyPlexStatistics(page, artifactPath) {
  const periods = [];
  let rescans = 0;
  let withWatchTime = false;
  const watchTime = { hours: 49.2, source: 'Plex server totals (all time)', plexAllTimeHours: 49.2,
    plexAllTimeMovieHours: 7.7, plexAllTimeSeriesHours: 41.5, plexUpdatedAt: '2026-10-20T10:00:00Z' };
  const session = async route => {
    const response = await route.fetch();
    await route.fulfill({ response, json: { ...await response.json(), demo: false } });
  };
  const dashboard = async route => {
    const response = await route.fetch();
    const data = await response.json();
    const allTime = !new URL(route.request().url()).searchParams.has('days');
    await route.fulfill({ response, json: { ...data, plays: 0, recordedPlays: 21, nativeHistoryPlays: 21,
      watchHours: withWatchTime && allTime ? watchTime.hours : null, watchTime: withWatchTime ? watchTime : data.watchTime, measuredSessions: 0,
      timeline: data.timeline.map((day, index) => ({ ...day, plays: 0, native: index < 21 ? 1 : 0, hours: 0 })),
      topTitles: data.topTitles.map(title => ({ ...title, plays: 0, nativeHistoryPlays: 3, recordedPlays: 3, watchHours: null })) } });
  };
  const people = async route => {
    const response = await route.fetch();
    const data = await response.json();
    const days = new URL(route.request().url()).searchParams.get('days');
    periods.push(days);
    const decorate = (person, index) => ({ ...person,
      name: index === 0 ? 'Plex owner' : 'Kids', email: index === 0 ? 'owner@example.test' : null,
      plays: 0, nativeHistoryPlays: index === 0 ? 21 : 2, recordedPlays: index === 0 ? 21 : 2,
      watchHours: withWatchTime && index === 0 && days == null ? watchTime.hours : null,
      watchTime: withWatchTime && index === 0 ? watchTime : person.watchTime,
      accounts: [{ ...person.accounts[0], provider: 'plex', isManaged: index === 1, identityResolved: true }] });
    await route.fulfill({ response, json: Array.isArray(data) ? data.slice(0, 2).map(decorate) : data.person
      ? { ...data, person: decorate(data.person, 0), sources: data.sources.map(source => ({ ...source, watchTime })) }
      : { ...data, items: data.items.slice(0, 2).map(decorate), total: Math.min(data.total, 2), page: 1 } });
  };
  const rescan = async route => {
    expect(route.request().method()).toBe('POST');
    expect(route.request().headers()['x-csrf-token']).toBeTruthy();
    rescans++;
    await route.fulfill({ status: 202, body: '' });
  };
  const routes = [['**/api/v1/auth/session', session], ['**/api/v1/dashboard*', dashboard],
    ['**/api/v1/people*', people], ['**/api/v1/people/browse?*', people], ['**/api/v1/people/*/activity?*', people], ['**/api/v1/sync/demo-plex?fullHistory=true', rescan]].map(([pattern, handler]) => [pattern, cancelSafeRoute(handler)]);
  for (const [pattern, handler] of routes) await page.route(pattern, handler);
  try {
    await page.getByRole('link', { name: 'Overview', exact: true }).click();
    await page.reload();
    const stat = page.locator('lens-stat[label="Recorded plays"]');
    await expect(stat.locator('.stat-value')).toHaveText('21');
    await expect(stat).toContainText('0 qualified · 21 native records');
    await expect(page.getByText('Recorded plays over time', { exact: true })).toBeVisible();
    await page.getByRole('link', { name: 'People', exact: true }).click();
    const owner = page.locator('.person-card').filter({ has: page.getByRole('heading', { name: 'Plex owner', exact: true }) });
    await expect(owner).toContainText('owner@example.test');
    await expect(owner.locator('.person-stats > div').nth(1)).toContainText('21Recorded plays');
    await expect(owner.locator('.person-stats > div').first()).toContainText('—Watch hours');
    await expect(page.locator('.person-card').filter({ has: page.getByRole('heading', { name: 'Kids', exact: true }) })).toContainText('Managed profile');
    withWatchTime = true;
    await page.getByLabel('Reporting period', { exact: true }).selectOption('');
    await expect.poll(() => periods.at(-1)).toBeNull();
    await expect(owner.locator('.person-stats > div').first()).toContainText('49.2Watch hours');
    await owner.getByRole('button', { name: 'View activity', exact: true }).click();
    await page.getByRole('button', { name: 'Sources & calculations', exact: true }).click();
    await page.getByRole('dialog').getByText('Server-reported reference', { exact: true }).first().click();
    await expect(page.getByRole('dialog')).toContainText('7.7 movie hrs');
    await expect(page.getByRole('dialog')).toContainText('41.5 TV hrs');
    await expect(page.getByRole('dialog')).toContainText('all time and all server libraries');
    await page.getByRole('button', { name: 'Close dialog', exact: true }).click();
    await page.screenshot({ path: path.join(artifactPath, 'plex-only-people.png'), fullPage: true });
    await page.getByRole('link', { name: 'Overview', exact: true }).click();
    await expect(page.locator('lens-stat[label="Time well spent"] .stat-value')).toHaveText('49.2 hrs');
    await expect(page.getByText('Recorded plays over time', { exact: true })).toBeVisible();
    await page.getByRole('link', { name: 'People', exact: true }).click();
    await page.getByLabel('Reporting period', { exact: true }).selectOption('30');
    await expect.poll(() => periods.at(-1)).toBe('30');
    await expect(owner.locator('.person-stats > div').first()).toContainText('—Watch hours');
    await page.getByRole('link', { name: 'Sync status', exact: true }).click();
    const button = page.getByRole('button', { name: 'Rescan all history for Plex · Home', exact: true });
    await expect(button).toBeEnabled();
    await button.click();
    await expect.poll(() => rescans).toBe(1);
    await expect(page.locator('.toast[role="status"]')).toContainText('Import queued');
  } finally {
    for (const [pattern, handler] of routes) await page.unroute(pattern, handler);
    await page.reload();
  }
};
