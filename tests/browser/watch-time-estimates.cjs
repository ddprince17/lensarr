const cancelSafeRoute = require('./cancel-safe-route.cjs');
const path = require('path');
const { expect } = require('../../src/DavidHome.MediaLibrary.Reporting/Frontend/node_modules/@playwright/test');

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
      topTitles: data.topTitles.map(annotate), topPeople: data.topPeople.map(annotate),
      timeline: data.timeline.map((day, index) => ({ ...day, hours: index === 0 ? 1 : 0,
        estimatedHours: index === 0 ? 2 : 0, estimatedPlays: index === 0 ? 2 : 0 })) } });
  };
  const people = async route => {
    const response = await route.fetch();
    const data = await response.json();
    await route.fulfill({ response, json: Array.isArray(data) ? data.map(annotate) : data.person
      ? { ...data, person: annotate(data.person), sources: data.sources.map(source => ({ ...source, watchTime: time })) }
      : { ...data, items: data.items.map(annotate) } });
  };
  const library = async route => {
    const response = await route.fetch();
    const data = await response.json();
    await route.fulfill({ response, json: { ...data, items: data.items.map(annotate) } });
  };
  const watchers = async route => {
    const response = await route.fetch();
    const data = await response.json();
    await route.fulfill({ response, json: { ...data, items: data.items.map(annotate) } });
  };
  const routes = [['**/api/v1/dashboard*', dashboard], ['**/api/v1/people*', people], ['**/api/v1/people/browse?*', people], ['**/api/v1/people/*/activity?*', people],
    ['**/api/v1/library?*', library], ['**/api/v1/library/*/watchers*', watchers]].map(([pattern, handler]) => [pattern, cancelSafeRoute(handler)]);
  for (const [pattern, handler] of routes) await page.route(pattern, handler);
  try {
    await page.getByRole('link', { name: 'Overview', exact: true }).click();
    await page.reload();
    await expect(page.locator('lens-stat[label="Time well spent"] .stat-value')).toHaveText('≈ 3 hrs');
    await expect(page.getByText('Watch hours, including estimates', { exact: true })).toBeVisible();
    await expect(page.locator('dashboard-page > .watch-time-estimate')).toContainText('1 known hrs + 2 estimated hrs');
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
    await expect(page.locator('dashboard-page > .plex-watch-time')).toContainText('49.2 hrs');
    await expect(page.locator('dashboard-page > .watch-time-estimate')).toContainText('2 estimated hrs');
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
    await expect(page.getByRole('dialog')).toContainText('Runtime estimates assume full viewing');
    await page.setViewportSize({ width: 390, height: 844 });
    await expect(page.getByRole('dialog')).toBeVisible();
    await page.screenshot({ path: path.join(artifactPath, 'estimated-watch-hours-mobile.png'), fullPage: true });
    await page.setViewportSize({ width: 1440, height: 1000 });
    await page.getByRole('button', { name: 'Close dialog', exact: true }).click();

    await page.getByRole('link', { name: 'Media library', exact: true }).click();
    const row = page.locator('library-page tbody tr').first();
    await expect(row.locator('td').nth(2)).toContainText('≈ 3');
    await expect(row.locator('td').nth(2)).toContainText('2 estimated hrs');
    await row.locator('.title-cell').click();
    const dialog = page.getByRole('dialog');
    await expect(dialog.locator('.watch-time-estimate').first()).toContainText('2 estimated hrs');
    await expect(dialog.locator('tbody .watch-time-estimate').first()).toContainText('Full viewing assumed');
    await page.screenshot({ path: path.join(artifactPath, 'estimated-watch-hours-title.png'), fullPage: true });
    await page.getByRole('button', { name: 'Close dialog', exact: true }).click();
  } finally {
    for (const [pattern, handler] of routes) await page.unroute(pattern, handler);
    await page.setViewportSize({ width: 1440, height: 1000 });
    await page.reload();
  }
};
