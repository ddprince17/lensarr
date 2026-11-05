const path = require('path');
const { expect } = require('../../src/DavidHome.Lensarr/Frontend/node_modules/@playwright/test');

module.exports = async function verifyCleanupCandidates(page, artifactPath) {
  const routePattern = '**/api/v1/cleanup/preview?*';
  const watchersPattern = '**/api/v1/library/*/watchers*';
  const viewport = page.viewportSize();
  const origin = new URL(page.url()).origin;
  const base = (await (await page.request.get(origin + '/api/v1/library?pageSize=1')).json()).items[0];
  const approximate = { hours: 3, knownHours: 1, estimatedHours: 2, estimatedPlays: 2, missingDurationPlays: 1, source: 'Measured sessions and runtime estimates' };
  const candidates = Array.from({ length: 230 }, (_, i) => {
    const watchTime = i === 1 ? { hours: 3, knownHours: 3, estimatedPlays: 0, source: 'Measured sessions' }
      : i === 2 ? { hours: null, estimatedPlays: 0, missingDurationPlays: 1, source: 'Duration unavailable' } : approximate;
    return { item: { ...base, kind: 'movie', key: `eligible-${i}`, title: `Quiet title ${String(i + 1).padStart(3, '0')}`, year: i === 0 ? 1999 : 2020, watchHours: watchTime.hours, watchTime }, eligible: true, reasons: [], warnings: ['History coverage is unconfirmed; eligibility uses imported playback history'] };
  }).concat(Array.from({ length: 72 }, (_, i) => ({ item: { ...base, kind: 'movie', key: `blocked-${i}`, title: `Preserved title ${String(i + 1).padStart(3, '0')}`, watchHours: 3, watchTime: approximate }, eligible: false, reasons: ['Preservation rule: Family animation'], warnings: [] })));
  let requests = 0;
  const preview = async route => {
    requests++;
    const q = new URL(route.request().url()).searchParams;
    const search = (q.get('search') || '').trim().toLowerCase();
    const matches = candidates.filter(c => (q.get('showBlocked') === 'true' || c.eligible) && `${c.item.title} ${c.item.year} ${c.reasons.join(' ')} ${c.warnings.join(' ')}`.toLowerCase().includes(search));
    const offset = Number(q.get('cursor') || 0), size = Number(q.get('pageSize'));
    await route.fulfill({ json: { items: matches.slice(offset, offset + size), hasMore: offset + size < matches.length, nextCursor: offset + size < matches.length ? String(offset + size) : null, pageSize: size } });
  };
  const watchers = async route => {
    const key = decodeURIComponent(new URL(route.request().url()).pathname.split('/').at(-2));
    await route.fulfill({ json: { items: [{ id: 'cleanup-viewer', name: `Viewer for ${key}`, plays: 1, recordedPlays: 1, nativeHistoryPlays: 0, providerPlayCount: null, watchHours: 3, watchTime: approximate, lastPlayedAt: null }], hasMore: false, nextCursor: null, pageSize: 24 } });
  };
  await page.route(routePattern, preview);
  await page.route(watchersPattern, watchers);
  try {
    await page.reload();
    const review = page.getByRole('region', { name: 'Cleanup candidates', exact: true });
    const rows = review.locator('tbody tr');
    const search = review.getByRole('searchbox', { name: 'Search cleanup titles', exact: true });
    const blocked = review.getByRole('checkbox', { name: 'Show ineligible titles', exact: true });
    const selectPage = review.getByRole('checkbox', { name: 'Select eligible titles on this page', exact: true });
    const pagination = review.getByRole('navigation', { name: 'Titles pages', exact: true });
    const next = pagination.getByRole('button', { name: 'Next', exact: true });
    const previous = pagination.getByRole('button', { name: 'Previous', exact: true });
    const pageSize = pagination.getByLabel('Titles per page', { exact: true });
    const selection = review.locator('.cleanup-selection-summary');
    const dialog = page.getByRole('dialog');
    const inspectTitle = async (title, key, keyboard = false) => {
      const button = review.getByRole('button', { name: `View details for ${title}`, exact: true });
      if (keyboard) {
        await button.focus();
        await button.press('Enter');
      } else {
        await button.click();
      }
      await expect(dialog).toBeVisible();
      await expect(dialog.locator('media-detail').getByRole('heading', { name: title, exact: true })).toBeVisible();
      await expect(dialog.getByText('First observed by this app', { exact: true })).toBeVisible();
      await expect(dialog.getByRole('table', { name: 'Who watched', exact: true })).toContainText(`Viewer for ${key}`);
      await expect(dialog.getByRole('heading', { name: 'Catalog sources', exact: true })).toBeVisible();
      await expect(dialog.getByRole('button', { name: 'Preserve this title', exact: true })).toBeVisible();
      await expect(dialog.getByRole('button', { name: 'Close dialog', exact: true })).toBeFocused();
      expect(await page.evaluate(() => document.body.scrollWidth <= innerWidth)).toBe(true);
      await page.keyboard.press('Escape');
      await expect(dialog).not.toBeVisible();
      await expect(button).toBeFocused();
      await expect(page).toHaveURL(/#cleanup$/);
    };
    await expect(rows).toHaveCount(24); await expect(previous).toBeDisabled();
    await expect(rows.first().locator('td').nth(4)).toContainText('≈ 3');
    await expect(rows.nth(1).locator('td').nth(4)).toHaveText('3'); await expect(rows.nth(2).locator('td').nth(4)).toHaveText('—');
    await rows.first().getByText('History guidance', { exact: true }).click();
    await expect(rows.first().getByText('History coverage is unconfirmed; eligibility uses imported playback history', { exact: true })).toBeVisible();
    await inspectTitle('Quiet title 001', 'eligible-0');
    await expect(selection).toContainText('0 whole titles');
    await review.getByRole('checkbox', { name: 'Select Quiet title 001', exact: true }).check();
    await expect(dialog).not.toBeVisible();
    await inspectTitle('Quiet title 001', 'eligible-0', true);
    await expect(selection).toContainText('1 whole title');
    await expect(review.getByRole('checkbox', { name: 'Select Quiet title 001', exact: true })).toBeChecked();
    await next.click(); await expect(rows.first()).toContainText('Quiet title 025');
    await expect(selection).toContainText('1 selected target not shown in this view'); await selectPage.check();
    await expect(selection).toContainText('25 whole titles'); await previous.click();
    await expect.poll(() => selectPage.evaluate(e => e.indeterminate)).toBe(true);
    await search.fill('Quiet title 048'); await expect(rows).toHaveCount(1);
    await expect(review.getByRole('checkbox', { name: 'Select Quiet title 048', exact: true })).toBeChecked();
    await search.fill('no match for paging'); await expect(review.getByText('No matching titles', { exact: true })).toBeVisible();
    await expect(next).toBeDisabled(); await expect(selection).toContainText('25 whole titles');
    await search.fill('1999'); await expect(rows).toHaveCount(1); await expect(rows.first()).toContainText('Quiet title 001');
    await blocked.check(); await search.fill('Family animation'); await expect(rows).toHaveCount(24); await expect(selectPage).toBeDisabled();
    await expect(review.getByRole('checkbox', { name: 'Select Preserved title 001', exact: true })).toBeDisabled();
    await inspectTitle('Preserved title 001', 'blocked-0');
    await expect(selection).toContainText('25 whole titles');
    await expect(search).toHaveValue('Family animation');
    await expect(blocked).toBeChecked();
    await expect(review.getByRole('checkbox', { name: 'Select Preserved title 001', exact: true })).toBeDisabled();
    await pageSize.selectOption('96'); await expect(rows).toHaveCount(72); await expect(next).toBeDisabled();
    await search.clear(); await blocked.uncheck(); await expect(rows).toHaveCount(96);
    await review.getByRole('button', { name: 'Clear selection', exact: true }).click();
    await selectPage.check(); await next.click(); await expect(rows.first()).toContainText('Quiet title 097'); await selectPage.check();
    await expect(selection).toContainText('192 whole titles'); await next.click(); await expect(rows).toHaveCount(38); await selectPage.click();
    await expect(selection).toContainText('200 whole titles'); await expect(selectPage).toBeDisabled();
    await expect(review.getByRole('checkbox', { name: 'Select Quiet title 230', exact: true })).toBeDisabled();
    await inspectTitle('Quiet title 230', 'eligible-229', true);
    await expect(selection).toContainText('200 whole titles');
    await expect(review.getByRole('checkbox', { name: 'Select Quiet title 230', exact: true })).toBeDisabled();
    expect(requests).toBeGreaterThan(10);
    await pageSize.selectOption('24'); await expect(rows).toHaveCount(24); await expect(previous).toBeDisabled();
    await page.screenshot({ path: path.join(artifactPath, 'cleanup-pagination-desktop.png'), fullPage: true });
    await page.setViewportSize({ width: 390, height: 844 }); await search.fill('Quiet title 001'); await expect(rows).toHaveCount(1); await review.scrollIntoViewIfNeeded();
    expect(await page.evaluate(() => document.body.scrollWidth <= innerWidth)).toBe(true);
    await inspectTitle('Quiet title 001', 'eligible-0');
    await expect(selection).toContainText('200 whole titles');
    await page.screenshot({ path: path.join(artifactPath, 'cleanup-pagination-mobile.png'), fullPage: true });
  } finally { await page.unroute(routePattern, preview); await page.unroute(watchersPattern, watchers); await page.setViewportSize(viewport); await page.reload(); }
};
