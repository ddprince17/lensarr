const cancelSafeRoute = require('./cancel-safe-route.cjs');
const path = require('path');
const { expect } = require('../../src/DavidHome.Lensarr/Frontend/node_modules/@playwright/test');

module.exports = async function verifyJellyfinWatchTimeEstimates(page, artifactPath) {
  let saved;
  let previousPeriod;
  const estimated = { hours: 3, knownHours: 1, estimatedHours: 2, estimatedPlays: 2,
    activityEstimatedHours: 2, activityEstimatedPlays: 2, missingDurationPlays: 0,
    source: 'Measured sessions and Jellyfin playback activity estimates (elapsed time; includes pauses)' };
  const recent = { hours: 0.75, knownHours: 0.5, estimatedHours: 0.25, estimatedPlays: 1,
    activityEstimatedHours: 0.25, activityEstimatedPlays: 1, missingDurationPlays: 0,
    source: estimated.source };
  const annotate = (item, time = estimated) => ({ ...item, watchHours: time.hours, watchTime: time });
  const session = async route => {
    const response = await route.fetch();
    await route.fulfill({ response, json: { ...await response.json(), demo: false } });
  };
  const connections = async route => {
    const response = await route.fetch();
    await route.fulfill({ response, json: [...await response.json(), ...(saved ? [saved] : [])] });
  };
  const save = async route => {
    if (route.request().method() !== 'PUT') return route.fallback();
    const submitted = route.request().postDataJSON();
    expect(submitted.kind).toBe('jellyfin');
    expect(submitted.importPlaybackReporting).toBe(false);
    const { secret, ...connection } = submitted;
    saved = { ...connection, name: 'Jellyfin estimates fixture', hasSecret: true };
    await route.fulfill({ json: saved });
  };
  const dashboard = async route => {
    const response = await route.fetch();
    const data = await response.json();
    const time = new URL(route.request().url()).searchParams.has('days') ? recent : estimated;
    await route.fulfill({ response, json: { ...annotate(data, time), measuredSessions: 1,
      sources: data.sources.filter(source => source.provider === 'jellyfin').map(source => ({ ...source, watchTime: time })),
      topTitles: data.topTitles.map(item => annotate(item, time)),
      topPeople: data.topPeople.map(item => annotate(item, time)),
      timeline: data.timeline.map((day, index) => ({ ...day, hours: index === 0 ? 0.5 : 0,
        estimatedHours: index === 0 ? 0.25 : 0, estimatedPlays: index === 0 ? 1 : 0 })) } });
  };
  const people = async route => {
    const response = await route.fetch();
    const data = await response.json();
    await route.fulfill({ response, json: Array.isArray(data) ? data.map(item => annotate(item)) : data.person
      ? { ...data, person: annotate(data.person), sources: data.sources.map(source => ({ ...source, watchTime: estimated })) }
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
  const cleanup = async route => {
    const response = await route.fetch();
    const data = await response.json();
    await route.fulfill({ response, json: { ...data, items: data.items.map(candidate => ({ ...candidate, item: annotate(candidate.item) })) } });
  };
  const routes = [['**/api/v1/auth/session', session], ['**/api/v1/connections', connections],
    ['**/api/v1/connections/*', save], ['**/api/v1/dashboard*', dashboard],
    ['**/api/v1/people*', people], ['**/api/v1/people/browse?*', people], ['**/api/v1/people/*/activity?*', people], ['**/api/v1/tv/discover?*', library], ['**/api/v1/tv/*/scopes/*/overview?*', scopeOverview],
    ['**/api/v1/tv/*/scopes/*/viewers*', people], ['**/api/v1/tv/discover/preview?*', cleanup]].map(([pattern, handler]) => [pattern, cancelSafeRoute(handler)]);
  for (const [pattern, handler] of routes) await page.route(pattern, handler);
  try {
    await page.getByRole('link', { name: 'Settings', exact: true }).click();
    await page.reload();
    await page.getByRole('button', { name: 'Add connection', exact: true }).click();
    await page.getByLabel('Platform', { exact: true }).selectOption('jellyfin');
    const option = page.getByRole('checkbox', { name: 'Estimate watch hours from playback activity', exact: true });
    await expect(option).not.toBeChecked();
    await expect(page.getByRole('dialog')).toContainText('No Playback Reporting plugin is required.');
    await page.getByLabel('Base URL', { exact: true }).fill('http://jellyfin-fixture.test');
    await page.getByLabel('API token or key', { exact: true }).fill('fixture-only');
    await page.getByRole('checkbox', { name: 'Import Jellyfin Playback Reporting history', exact: true }).uncheck();
    await option.check();
    await page.screenshot({ path: path.join(artifactPath, 'jellyfin-estimates-setting.png'), fullPage: true });
    await page.getByRole('button', { name: 'Test & save connection', exact: true }).click();
    await expect(page.getByRole('dialog')).not.toBeVisible();
    expect(saved.estimateWatchTime).toBe(true);
    const card = page.locator('.connection-card').filter({ has: page.getByRole('heading', { name: 'Jellyfin estimates fixture', exact: true }) });
    await card.getByRole('button', { name: 'Configure', exact: true }).click();
    await expect(page.getByLabel('Platform', { exact: true })).toHaveValue('jellyfin');
    await expect(option).toBeChecked();
    await option.uncheck();
    await page.getByRole('button', { name: 'Test & save connection', exact: true }).click();
    await expect(page.getByRole('dialog')).not.toBeVisible();
    expect(saved.estimateWatchTime).toBe(false);
    await card.getByRole('button', { name: 'Configure', exact: true }).click();
    await expect(option).not.toBeChecked();
    await page.getByRole('button', { name: 'Close dialog', exact: true }).click();

    await page.getByRole('link', { name: 'Overview', exact: true }).click();
    const period = page.getByLabel('Reporting period', { exact: true });
    previousPeriod = await period.inputValue();
    await period.selectOption('');
    await expect(page.locator('lens-stat[label="Time well spent"] .stat-value')).toHaveText('≈ 3 hrs');
    await page.getByText('Watch time sources', { exact: true }).click();
    await page.locator('watch-time-breakdown').getByText('How hours are calculated', { exact: true }).click();
    const details = page.locator('watch-time-breakdown');
    await expect(details).toContainText('1 known hours');
    await expect(details).toContainText('2 matched Jellyfin playback intervals. Elapsed time includes pauses');
    await expect(page.locator('.chart')).toHaveAttribute('aria-label', /0\.5 measured hours, 0\.3 estimated hours/);
    await page.screenshot({ path: path.join(artifactPath, 'jellyfin-estimated-watch-hours.png'), fullPage: true });

    await page.getByRole('link', { name: 'People', exact: true }).click();
    const person = page.locator('.person-card').first();
    await expect(person.locator('.person-stats')).toContainText('≈ 3');
    await expect(person).toContainText('Includes estimated time');
    await person.getByRole('button', { name: 'View activity', exact: true }).click();
    await page.getByRole('button', { name: 'Sources & calculations', exact: true }).click();
    await page.getByRole('dialog').getByText('How hours are calculated', { exact: true }).first().click();
    await expect(page.getByRole('dialog')).toContainText('Matched playback start/stop activity');
    await expect(page.getByRole('dialog')).toContainText('Elapsed time includes pauses');
    await page.getByRole('button', { name: 'Close dialog', exact: true }).click();
    await page.getByRole('link', { name: 'Media library', exact: true }).click();
    await page.getByLabel('Search library', { exact: true }).fill('Arrival');
    const row = page.getByRole('button', { name: 'View details for Arrival', exact: true });
    await row.click();
    await expect(page.getByRole('dialog').locator('.watch-time-estimate').first()).toContainText('Incomplete or ambiguous pairs stay unknown');
    await page.getByRole('button', { name: 'Close dialog', exact: true }).click();
    await page.getByRole('link', { name: /Library cleanup/ }).click();
    await page.locator('cleanup-candidates .tv-title-button').first().click();
    await expect(page.getByRole('dialog').locator('.watch-time-estimate').first()).toContainText('2 matched Jellyfin playback intervals');
    await page.getByRole('button', { name: 'Close dialog', exact: true }).click();

    await page.getByRole('link', { name: 'Overview', exact: true }).click();
    await page.getByLabel('Reporting period', { exact: true }).selectOption('30');
    await expect(page.locator('lens-stat[label="Time well spent"] .stat-value')).toHaveText('≈ 0.8 hrs');
    await expect(page.locator('watch-time-breakdown')).toContainText('1 matched Jellyfin playback interval.');
    await page.getByLabel('Reporting period', { exact: true }).selectOption(previousPeriod);
  } finally {
    await page.waitForLoadState('networkidle');
    for (const [pattern, handler] of routes) await page.unroute(pattern, handler);
    await page.reload();
  }
};
