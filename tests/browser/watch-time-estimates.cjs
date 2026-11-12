const cancelSafeRoute = require('./cancel-safe-route.cjs');
const path = require('path');
const { expect } = require('../../src/DavidHome.Lensarr/Frontend/node_modules/@playwright/test');

module.exports = async function verifyWatchTimeEstimates(page, artifactPath) {
  const time = { hours: 3, knownHours: 1, estimatedHours: 2, estimatedPlays: 2, missingDurationPlays: 1,
    source: 'Measured sessions and runtime estimates', plexAllTimeHours: null,
    plexAllTimeMovieHours: null, plexAllTimeSeriesHours: null, plexUpdatedAt: null };
  const overviewTime = { ...time, plexAllTimeHours: 49.2, plexAllTimeMovieHours: 7.7,
    plexAllTimeSeriesHours: 41.5, plexUpdatedAt: '2026-10-20T10:00:00Z' };
  const annotate = item => ({ ...item, watchHours: time.hours, watchTime: time });
  const dashboard = async route => {
    const response = await route.fetch();
    const data = await response.json();
    await route.fulfill({ response, json: { ...annotate(data), watchTime: overviewTime, measuredSessions: 1,
      sources: data.sources.filter(source => source.provider === 'plex').map(source => ({ ...source, watchTime: overviewTime })),
      topTitles: data.topTitles.map(annotate), topPeople: data.topPeople.map(annotate),
      timeline: data.timeline.map((day, index) => ({ ...day, hours: index === 0 ? 1 : 0,
        estimatedHours: index === 0 ? 2 : 0, estimatedPlays: index === 0 ? 2 : 0 })) } });
  };
  const people = async route => {
    const response = await route.fetch();
    const data = await response.json();
    await route.fulfill({ response, json: Array.isArray(data) ? data.map(annotate) : data.person
      ? { ...data, person: annotate(data.person), sources: data.sources.map(source => ({ ...source, watchTime: time })) }
      : { ...data, items: data.items.map(row => row.item ? ({ ...row, item: annotate(row.item) }) : annotate(row)) } });
  };
  const library = async route => {
    const response = await route.fetch();
    const data = await response.json();
    await route.fulfill({ response, json: { ...data, items: data.items.map(row => row.item ? ({ ...row, item: annotate(row.item) }) : annotate(row)) } });
  };
  const scopeOverview = async route => {
    const response = await route.fetch(), data = await response.json();
    await route.fulfill({ response, json: { ...data, item: annotate(data.item) } });
  };
  const watchers = async route => {
    const response = await route.fetch();
    const data = await response.json();
    await route.fulfill({ response, json: { ...data, items: data.items.map(row => row.item ? ({ ...row, item: annotate(row.item) }) : annotate(row)) } });
  };
  const routes = [['**/api/v1/dashboard*', dashboard], ['**/api/v1/people*', people], ['**/api/v1/people/browse?*', people], ['**/api/v1/people/*/activity?*', people],
    ['**/api/v1/tv/discover?*', library], ['**/api/v1/tv/*/scopes/*/overview?*', scopeOverview], ['**/api/v1/tv/*/scopes/*/viewers*', watchers]].map(([pattern, handler]) => [pattern, cancelSafeRoute(handler)]);
  for (const [pattern, handler] of routes) await page.route(pattern, handler);
  try {
    await page.getByRole('link', { name: 'Overview', exact: true }).click();
    await page.reload();
    await expect(page.locator('lens-stat[label="Time well spent"] .stat-value')).toHaveText('≈ 3 hrs');
    await expect(page.getByText('Watch hours, including estimates', { exact: true })).toBeVisible();
    await expect(page.locator('watch-time-breakdown > details > summary .watch-time-summary')).toContainText('1 known hours');
    await expect(page.locator('.chart')).toHaveAttribute('aria-label', /1 measured hours, 2 estimated hours/);
    const period = page.getByLabel('Reporting period', { exact: true });
    const previousPeriod = await period.inputValue();
    if (previousPeriod !== '') {
      const allHistory = page.waitForResponse(response => {
        const url = new URL(response.url());
        return url.pathname === '/api/v1/dashboard' && !url.searchParams.has('days');
      });
      await period.selectOption('');
      await allHistory;
    }
    await expect(page.locator('lens-stat[label="Time well spent"] .stat-value')).toHaveText('≈ 3 hrs');
    await page.getByText('Watch time sources', { exact: true }).click();
    await page.locator('watch-time-breakdown .server-dashboard-total > summary').click();
    await expect(page.locator('watch-time-breakdown .server-dashboard-total')).toContainText('49.2 hrs');
    await expect(page.locator('watch-time-breakdown > details > summary .watch-time-summary')).toContainText('2 estimated hours');
    await page.screenshot({ path: path.join(artifactPath, 'estimated-watch-hours-all-time.png'), fullPage: true });
    if (previousPeriod !== '') await period.selectOption(previousPeriod);

    await page.getByRole('link', { name: 'People', exact: true }).click();
    const person = page.locator('.person-card').first();
    await expect(person.locator('.person-stats')).toContainText('≈ 3');
    await expect(person).toContainText('Includes estimated time');
    await person.getByRole('button', { name: 'View activity', exact: true }).click();
    await expect(page.getByRole('dialog').locator('.person-duration-summary')).toContainText('2 estimated hours');
    await expect(page.getByRole('dialog').locator('.person-duration-summary')).toContainText('1 record with unavailable duration');
    await page.getByRole('button', { name: 'Sources & calculations', exact: true }).click();
    await page.getByRole('dialog').getByText('How hours are calculated', { exact: true }).first().click();
    await expect(page.getByRole('dialog')).toContainText('Runtime estimates assume full viewing');
    await page.setViewportSize({ width: 390, height: 844 });
    await expect(page.getByRole('dialog')).toBeVisible();
    await page.screenshot({ path: path.join(artifactPath, 'estimated-watch-hours-mobile.png'), fullPage: true });
    await page.setViewportSize({ width: 1440, height: 1000 });
    await page.getByRole('button', { name: 'Close dialog', exact: true }).click();

    await page.getByRole('link', { name: 'Media library', exact: true }).click();
    await page.getByLabel('Search library', { exact: true }).fill('Arrival');
    const row = page.getByRole('button', { name: 'View details for Arrival', exact: true });
    await row.click();
    const dialog = page.getByRole('dialog');
    await expect(dialog.locator('.watch-time-estimate').first()).toContainText('2 estimated hrs');
    await dialog.locator('[data-evidence="viewers"] > summary').click();
    await dialog.locator('.watch-time-disclosure > summary').first().click();
    await expect(dialog.locator('tbody .watch-time-estimate').first()).toContainText('Full viewing assumed');
    await page.screenshot({ path: path.join(artifactPath, 'estimated-watch-hours-title.png'), fullPage: true });
    await page.getByRole('button', { name: 'Close dialog', exact: true }).click();
  } finally {
    for (const [pattern, handler] of routes) await page.unroute(pattern, handler);
    await page.setViewportSize({ width: 1440, height: 1000 });
    await page.reload();
  }
};
