const path = require('path');
const { expect } = require('../../src/DavidHome.Lensarr/Frontend/node_modules/@playwright/test');
const { hit, overview } = require('./discovery-fixture.cjs');
module.exports = async function verifyCleanupCandidates(page, artifactPath) {
  const viewport = page.viewportSize(), origin = new URL(page.url()).origin;
  const base = (await (await page.request.get(origin + '/api/v1/library?pageSize=1')).json()).items[0];
  const candidates = Array.from({ length: 230 }, (_, i) => ({ item: { ...base, kind: 'movie', key: `eligible-${i}`, title: `Quiet title ${String(i + 1).padStart(3, '0')}`, year: i === 0 ? 1999 : 2020 }, eligible: true, reasons: [], warnings: [] }))
    .concat(Array.from({ length: 72 }, (_, i) => ({ item: { ...base, kind: 'movie', key: `blocked-${i}`, title: `Preserved title ${String(i + 1).padStart(3, '0')}` }, eligible: false, reasons: ['Preservation rule: Family animation'], warnings: [] })));
  const patterns = [];
  const route = async (pattern, handler) => { patterns.push([pattern, handler]); await page.route(pattern, handler); };
  const browseQueries = [], certifications = [];
  const observe = request => { if (/\/scopes\/[^/]+\/preview|\/cleanup\/selections\/preview/.test(request.url())) certifications.push(request.url()); };
  page.on('request', observe);
  await route('**/api/v1/tv/discover/preview?*', async route => {
    const q = new URL(route.request().url()).searchParams; browseQueries.push(q); const search = (q.get('search') || '').toLowerCase();
    const matches = candidates.filter(c => (q.get('showBlocked') === 'true' || c.eligible) && `${c.item.title} ${c.item.year} ${c.reasons.join(' ')}`.toLowerCase().includes(search));
    const offset = Number(q.get('cursor') || 0), size = Number(q.get('pageSize'));
    await route.fulfill({ json: { items: matches.slice(offset, offset + size).map(c => ({ ...hit(c.item, c.eligible, c.reasons), canReview: c.eligible,
      preparedSelection: { ...c, key: c.item.key, complete: c.eligible, fingerprint: 'fixture-only-' + c.item.key, revision: 'fixture',
        seasonNumber: null, episodeNumber: null, episodeCount: 0, episodeKeys: [], episodeFingerprints: {}, episodeAssets: {},
        assetKeys: [], sourceItemIds: [], sourceLabels: {} } })), totalCount: matches.length, revision: 'fixture', pageSize: size, hasMore: offset + size < matches.length, nextCursor: offset + size < matches.length ? String(offset + size) : null } });
  });
  await route('**/api/v1/tv/*/scopes/*/overview?*', async route => {
    const key = decodeURIComponent(new URL(route.request().url()).pathname.split('/').at(-2));
    await route.fulfill({ json: overview(candidates.find(c => c.item.key === key).item) });
  });
  await route('**/api/v1/tv/*/scopes/*/viewers?*', async route => {
    const key = decodeURIComponent(new URL(route.request().url()).pathname.split('/').at(-2));
    await route.fulfill({ json: { items: [{ id: 'viewer', name: `Viewer for ${key}`, recordedPlays: 1, watchHours: 3, watchTime: base.watchTime }], hasMore: false, nextCursor: null, pageSize: 24 } });
  });
  try {
    await page.reload(); const review = page.getByRole('region', { name: 'Cleanup candidates', exact: true });
    const rows = review.locator('tv-browse-list > .tv-row-list > .tv-row-group');
    const search = review.getByRole('searchbox', { name: 'Search cleanup titles', exact: true });
    const blocked = review.getByRole('checkbox', { name: 'Show ineligible titles', exact: true });
    const selectPage = review.getByRole('checkbox', { name: 'Select whole titles on this page', exact: true });
    const pagination = review.getByRole('navigation', { name: 'Titles pages', exact: true });
    const next = pagination.getByRole('button', { name: 'Next', exact: true }), previous = pagination.getByRole('button', { name: 'Previous', exact: true });
    const pageSize = pagination.getByLabel('Titles per page', { exact: true }), selection = review.locator('.cleanup-selection-summary');
    const inspect = async (title, key) => {
      const button = review.getByRole('button', { name: `View details for ${title}`, exact: true });
      await button.focus(); await button.press('Enter'); const dialog = page.getByRole('dialog');
      await expect(dialog.locator('media-detail h2')).toHaveText(title); await expect(dialog.getByText('First observed by this app', { exact: true })).toBeVisible();
      await expect(dialog.getByRole('button', { name: 'Close dialog', exact: true })).toBeFocused();
      await expect(dialog.locator('tv-hierarchy, tv-browse-list')).toHaveCount(0);
      await dialog.locator('[data-evidence="viewers"] > summary').click(); await expect(dialog.locator('.scope-viewers')).toContainText(`Viewer for ${key}`);
      await expect(dialog.getByRole('button', { name: 'Preserve this title', exact: true })).toBeVisible();
      await page.keyboard.press('Escape'); await expect(button).toBeFocused(); expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(true);
    };
    await expect(rows).toHaveCount(24); await expect(previous).toBeDisabled(); await inspect('Quiet title 001', 'eligible-0');
    await review.getByRole('checkbox', { name: 'Select Quiet title 001', exact: true }).click(); await expect(selection).toContainText('1 whole title');
    await next.click(); await expect(rows.first()).toContainText('Quiet title 025'); await expect(selection).toContainText('1 selected targets not shown'); await selectPage.click();
    await expect(selection).toContainText('25 whole titles'); await previous.click(); await expect.poll(() => selectPage.evaluate(e => e.indeterminate)).toBe(true);
    await search.fill('Quiet title 048'); await expect(rows).toHaveCount(1); await expect(review.getByRole('checkbox', { name: 'Select Quiet title 048', exact: true })).toBeChecked();
    await search.fill('no match for paging'); await expect(rows).toHaveCount(0); await expect(next).toBeDisabled(); await expect(selection).toContainText('25 whole titles');
    await blocked.check(); await search.fill('Family animation'); await expect(rows).toHaveCount(24); await expect(selectPage).toBeDisabled();
    await expect(review.getByRole('checkbox', { name: 'Select Preserved title 001', exact: true })).toBeDisabled(); await inspect('Preserved title 001', 'blocked-0');
    await pageSize.selectOption('96'); await expect(rows).toHaveCount(72); await search.clear(); await blocked.uncheck(); await expect(rows).toHaveCount(96);
    await review.getByRole('button', { name: 'Clear selection', exact: true }).click(); await selectPage.click(); await expect(selection).toContainText('96 whole titles', { timeout: 30000 }); await next.click(); await expect(rows.first()).toContainText('Quiet title 097'); await selectPage.click();
    await expect(selection).toContainText('192 whole titles', { timeout: 30000 }); await next.click(); await expect(rows).toHaveCount(38); await selectPage.click(); await expect(selection).toContainText('230 whole titles');
    for (const check of await rows.locator('input[type=checkbox]').all().then(all => all.slice(0, 8))) { await expect(check).toBeChecked(); await check.click(); await expect(check).not.toBeChecked(); }
    await expect(selection).toContainText('222 whole titles'); await inspect('Quiet title 230', 'eligible-229'); expect(browseQueries.some(query => query.has('cursor') && query.get('pageSize') === '96')).toBe(true); expect(browseQueries.some(query => query.get('showBlocked') === 'true' && query.get('search') === 'Family animation')).toBe(true);
    await pageSize.selectOption('24'); await expect(rows).toHaveCount(24); await page.screenshot({ path: path.join(artifactPath, 'cleanup-pagination-desktop.png'), fullPage: true });
    await page.setViewportSize({ width: 390, height: 844 }); await search.fill('Quiet title 001'); await expect(rows).toHaveCount(1); await inspect('Quiet title 001', 'eligible-0');
    await page.screenshot({ path: path.join(artifactPath, 'cleanup-pagination-mobile.png'), fullPage: true });
    expect(certifications).toEqual([]);
    console.log(JSON.stringify({ fixtureSelectionAcrossThreePages: true, zeroCertificationRequests: true }));
  } finally { page.off('request', observe); for (const [pattern, handler] of patterns) await page.unroute(pattern, handler); await page.setViewportSize(viewport); await page.reload(); }
};
