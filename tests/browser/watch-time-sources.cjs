const path = require('path');
const { expect } = require('../../src/DavidHome.MediaLibrary.Reporting/Frontend/node_modules/@playwright/test');
const cancelSafeRoute = require('./cancel-safe-route.cjs');

module.exports = async function verifyWatchTimeSources(page, artifacts) {
  const now = new Date().toISOString();
  const time = (hours, knownHours, estimatedHours, extra = {}) => ({
    hours, knownHours, estimatedHours, estimatedPlays: 2, activityEstimatedPlays: 0,
    activityEstimatedHours: null, missingDurationPlays: 0, source: 'Measured sessions and runtime estimates',
    plexAllTimeHours: null, plexAllTimeMovieHours: null, plexAllTimeSeriesHours: null, plexUpdatedAt: null, ...extra,
  });
  const plex = { connectionId: 'plex', name: 'Plex', provider: 'plex', evidenceProviders: ['plex', 'tautulli'],
    recordedPlays: 108, lastSuccessfulSync: now, needsAttention: false,
    watchTime: time(52.8, .5, 52.3, { plexAllTimeHours: 50, plexAllTimeMovieHours: 7.7, plexAllTimeSeriesHours: 42.3, plexUpdatedAt: now }) };
  const jellyfin = { connectionId: 'jellyfin', name: 'Jellyfin', provider: 'jellyfin', evidenceProviders: ['jellyfin'],
    recordedPlays: 360, lastSuccessfulSync: now, needsAttention: false,
    watchTime: time(71.3, 14.7, 56.6, { activityEstimatedHours: 56.6, activityEstimatedPlays: 2, missingDurationPlays: 178,
      source: 'Measured sessions and Jellyfin playback activity estimates (elapsed time; includes pauses)' }) };
  let onlyJellyfin = false;
  const dashboard = cancelSafeRoute(async route => {
    const response = await route.fetch();
    const data = await response.json();
    const combined = onlyJellyfin ? jellyfin.watchTime : time(124.1, 15.2, 108.9, { estimatedPlays: 4, missingDurationPlays: 178 });
    await route.fulfill({ response, json: { ...data, watchHours: combined.hours, watchTime: combined,
      sources: onlyJellyfin ? [jellyfin] : [plex, jellyfin] } });
  });
  await page.route('**/api/v1/dashboard*', dashboard);
  try {
    await page.goto(new URL('/#dashboard', page.url()).toString());
    await page.reload();
    const breakdown = page.locator('watch-time-breakdown');
    const toggle = breakdown.locator(':scope > details > summary');
    await expect(page.locator('lens-stat[label="Time well spent"] .stat-value')).toHaveText('≈ 124.1 hrs');
    await expect(page.locator('lens-stat[label="Time well spent"]')).toContainText('Includes estimated watch time');
    await expect(page.locator('dashboard-page > .plex-watch-time')).toHaveCount(0);
    await expect(toggle).toContainText('Plex, Jellyfin');
    await expect(toggle).toContainText('15.2 known hours');
    await expect(toggle).toContainText('108.9 estimated hours');
    await expect(breakdown.locator('.watch-source').first()).not.toBeVisible();
    await toggle.focus(); await page.keyboard.press('Enter');
    const plexSource = breakdown.getByRole('region', { name: 'Plex', exact: true });
    const jellyfinSource = breakdown.getByRole('region', { name: 'Jellyfin', exact: true });
    await expect(plexSource).toBeVisible(); await expect(jellyfinSource).toBeVisible();
    await expect(plexSource).toContainText('≈ 52.8 hrs');
    await expect(jellyfinSource).toContainText('≈ 71.3 hrs');
    await expect(jellyfinSource).toContainText('Imported playback history: Jellyfin');
    await expect(jellyfinSource.locator('.server-dashboard-total')).toHaveCount(0);
    await expect(breakdown).not.toContainText('Unavailable in this connection');
    await plexSource.locator('.server-dashboard-total > summary').click();
    await expect(plexSource.locator('.server-dashboard-total')).toContainText('50 hrs reported across all time');
    await expect(page.locator('lens-stat[label="Time well spent"] .stat-value')).toHaveText('≈ 124.1 hrs');
    await jellyfinSource.getByText('How hours are calculated', { exact: true }).click();
    await expect(jellyfinSource).toContainText('Matched playback start/stop activity');
    await expect(jellyfinSource).toContainText('includes pauses');
    await page.screenshot({ path: path.join(artifacts, 'overview-watch-time-sources.png'), fullPage: true, animations: 'disabled' });
    await page.setViewportSize({ width: 390, height: 844 });
    await expect(page.locator('.sidebar')).not.toBeInViewport();
    expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(true);
    await page.screenshot({ path: path.join(artifacts, 'overview-watch-time-sources-mobile.png'), fullPage: true, animations: 'disabled' });
    await page.evaluate(() => { document.documentElement.dataset.theme = 'dark'; });
    await page.screenshot({ path: path.join(artifacts, 'overview-watch-time-sources-dark.png'), fullPage: true, animations: 'disabled' });
    onlyJellyfin = true;
    await page.reload();
    await expect(toggle).toContainText('Jellyfin · 1 connection');
    await toggle.click();
    await expect(breakdown.locator('.watch-source')).toHaveCount(1);
    await expect(breakdown.locator('.watch-source')).toContainText('71.3 hrs');
    await expect(breakdown.locator('.server-dashboard-total')).toHaveCount(0);
    await expect(breakdown).not.toContainText('Plex');
    await page.screenshot({ path: path.join(artifacts, 'overview-jellyfin-only.png'), fullPage: true, animations: 'disabled' });
  } finally {
    await page.unroute('**/api/v1/dashboard*', dashboard);
    await page.setViewportSize({ width: 1440, height: 1000 });
    await page.reload();
  }
};
