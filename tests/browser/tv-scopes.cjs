const fs = require('node:fs');
const path = require('node:path');
const { expect } = require('../../src/DavidHome.Lensarr/Frontend/node_modules/@playwright/test');

// Uses isolated demo data. Neither the destructive CTA nor real provider APIs are invoked.
module.exports = async function verifyTvScopes(page, artifactPath, options = {}) {
  fs.mkdirSync(artifactPath, { recursive: true });
  const viewport = page.viewportSize(), origin = new URL(page.url()).origin, url = origin;
  expect((await (await page.request.get(origin + '/api/v1/auth/session')).json()).demo).toBe(true);
  const library = await (await page.request.get(origin + '/api/v1/library?kind=series&pageSize=96')).json();
  const root = options.rootName ? library.items.find(item => item.title === options.rootName) : library.items.find(item => !item.protectedItem && item.recordedPlays > 0);
  expect(root).toBeTruthy();
  const requests = [];
  const observe = request => { const address = new URL(request.url()); if (address.origin === origin && address.pathname.startsWith('/api/v1/')) requests.push({ path: address.pathname, query: address.searchParams, method: request.method() }); };
  page.on('request', observe);
  const certificates = () => requests.filter(request => /\/scopes\/[^/]+\/preview$/.test(request.path)).length;
  const selectedKeys = () => page.evaluate(() => [...document.querySelector('lensarr-app').cleanup.state.selected]);
  const take = async (name, target) => { if (target) await target.scrollIntoViewIfNeeded(); await expect(page.locator('.toast')).not.toBeVisible(); await page.screenshot({ path: path.join(artifactPath, name + '.png'), fullPage: !name.includes('mobile') }); };
  const waitDiscovery = (view, search, titleKey) => page.waitForResponse(response => { const address = new URL(response.url()); return address.pathname.endsWith('/tv/discover/preview') && address.searchParams.get('view') === view && (search === undefined || address.searchParams.get('search') === search) && (titleKey === undefined || address.searchParams.get('titleKey') === titleKey); });
  await page.getByRole('checkbox', { name: 'Include never-played titles', exact: true }).check();
  await page.getByRole('button', { name: 'Refresh preview', exact: true }).click();
  const candidates = page.getByRole('region', { name: 'Cleanup candidates', exact: true });
  const view = candidates.getByRole('combobox', { name: 'Cleanup view', exact: true });
  const search = candidates.getByRole('searchbox', { name: 'Search cleanup titles', exact: true });
  await search.fill(root.title);
  const rootRow = candidates.locator(`[data-scope="${root.key}"]`).first();
  const expand = rootRow.getByRole('button', { name: 'Expand seasons in ' + root.title, exact: true });
  await expect(expand).toBeVisible();
  await page.evaluate(() => { const app = document.querySelector('lensarr-app'); clearTimeout(app.toastTimer); clearInterval(app.timer); app.toast = ''; });
  const before = certificates(), childResponse = waitDiscovery('seasons', undefined, root.key);
  await expand.focus(); await page.keyboard.press('Enter');
  const seasons = await (await childResponse).json(); expect(seasons.pageSize).toBe(12);
  const season = seasons.items.find(row => row.seasonNumber === 1); expect(season).toBeTruthy();
  const seasonRow = candidates.locator(`[data-scope="${season.key}"]`).first();
  await expect(seasonRow).toBeVisible(); expect(certificates()).toBe(before);
  const episodesResponse = waitDiscovery('episodes', undefined, root.key);
  await seasonRow.getByRole('button', { name: 'Expand ' + season.title, exact: true }).click();
  const episodes = await (await episodesResponse).json(); const episode = episodes.items[0]; expect(episode).toBeTruthy();
  const episodeRow = candidates.locator(`[data-scope="${episode.key}"]`).first();
  await expect(episodeRow).toBeVisible(); expect(certificates()).toBe(before);
  await expect(candidates.getByRole('searchbox')).toHaveCount(1);
  await expect(candidates.getByRole('button', { name: /Filter (seasons|episodes)/ })).toHaveCount(0);
  // Checkbox rail precedes the disclosure at every depth, and leaves retain the same disclosure slot.
  const rails = await Promise.all([rootRow, seasonRow, episodeRow].map(row => row.locator(':scope > .tv-browser-row').evaluate(element => {
    const checkbox = element.querySelector(':scope > input'), disclosure = element.querySelector(':scope > .tv-disclosure, :scope > .tv-disclosure-space');
    return { check: checkbox.getBoundingClientRect().left, disclosure: disclosure.getBoundingClientRect().left };
  })));
  expect(Math.max(...rails.map(row => row.check)) - Math.min(...rails.map(row => row.check))).toBeLessThan(1);
  expect(rails.every(row => row.check < row.disclosure)).toBe(true);
  const wholePreview = page.waitForResponse(response => new URL(response.url()).pathname.endsWith('/cleanup/selections/preview'));
  const whole = rootRow.locator(':scope > .tv-browser-row > input'); await whole.check();
  expect((await (await wholePreview).json()).items[0].eligible).toBe(true); await expect(whole).toBeChecked();
  await episodeRow.locator(':scope > .tv-browser-row > input').uncheck(); expect(await selectedKeys()).not.toContain(root.key);
  expect(await selectedKeys()).toEqual([]);
  // Explicit season certification remains a real pending state, independent of timers/global renders.
  let release; const gate = new Promise(resolve => { release = resolve; });
  const hold = async route => { await Promise.race([gate, new Promise(resolve => setTimeout(resolve, 5000))]); await route.continue(); };
  await page.route('**/api/v1/tv/*/scopes/*/preview?*', hold);
  const checked = page.waitForResponse(response => /\/scopes\/[^/]+\/preview$/.test(new URL(response.url()).pathname));
  const seasonCheck = seasonRow.locator(':scope > .tv-browser-row > input'); await seasonCheck.click();
  await expect(seasonRow.getByText('Checking season…', { exact: true })).toBeVisible(); await expect(seasonCheck).not.toBeChecked();
  await expect(candidates.getByRole('button', { name: 'Create draft', exact: true })).toBeDisabled(); release();
  expect((await (await checked).json()).eligible).toBe(true); await expect(seasonCheck).toBeChecked();
  await page.unroute('**/api/v1/tv/*/scopes/*/preview?*', hold);
  await episodeRow.locator(':scope > .tv-browser-row > input').uncheck();
  await expect.poll(() => seasonCheck.evaluate(element => element.indeterminate)).toBe(true);
  const selected = await selectedKeys(); expect(selected.length).toBe(season.episodeCount - 1);
  await expect(candidates.locator('.cleanup-selection-summary')).toContainText(selected.length + ' episodes selected');
  await take('discovery-grouped-desktop');
  for (const width of [390, 320]) { await page.setViewportSize({ width, height: 844 }); expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(true); await take('discovery-grouped-mobile-' + width, seasonCheck); }
  await page.setViewportSize(viewport);
  if (episodes.hasMore) {
    const pager = seasonRow.getByRole('navigation', { name: 'Episodes pages', exact: true });
    await pager.getByRole('button', { name: 'Next', exact: true }).click(); await expect(pager).toContainText('Page 2'); expect(await selectedKeys()).toEqual(selected);
    await pager.getByRole('button', { name: 'Previous', exact: true }).click(); await expect(episodeRow).toBeVisible();
  }
  for (const mode of ['seasons', 'episodes']) {
    await view.selectOption(mode); await expect(view).toHaveValue(mode); expect(await selectedKeys()).toEqual(selected);
    const title = candidates.locator('.tv-title-button').first(); await expect(title).toContainText(root.title);
    await take('discovery-flat-' + mode + '-desktop');
    await page.setViewportSize({ width: 390, height: 844 }); await take('discovery-flat-' + mode + '-mobile', candidates); await page.setViewportSize(viewport);
  }
  // Browse beyond 200 through real bounded flat cursors, without changing the finite selection.
  await search.clear(); const flatPager = candidates.getByRole('navigation', { name: 'Episodes pages', exact: true });
  if (options.large) for (let index = 1; index < 10; index++) { await flatPager.getByRole('button', { name: 'Next', exact: true }).click(); await expect(flatPager).toContainText('Page ' + (index + 1)); }
  expect(await selectedKeys()).toEqual(selected);
  // A cursor invalidation is a scoped reload, never a silent selection replacement.
  const stale = async route => new URL(route.request().url()).searchParams.has('cursor') ? route.fulfill({ status: 409, json: { error: 'Library changed' } }) : route.continue();
  await page.route('**/api/v1/tv/discover/preview?*', stale);
  await flatPager.getByRole('button', { name: 'Next', exact: true }).click();
  await expect(candidates.getByRole('alert')).toContainText('The library changed. Reload this list.');
  await page.unroute('**/api/v1/tv/discover/preview?*', stale); await candidates.getByRole('button', { name: 'Reload list', exact: true }).click();
  await expect(flatPager).toContainText('Page 1'); expect(await selectedKeys()).toEqual(selected);
  await view.selectOption('grouped');
  // Global search returns direct child paths in one request; no per-parent search/auto-expansion.
  const searchExamples = [`${root.title} season 1`, `season 1 ${root.title}`, 'Season 1', `${root.title.split(' ')[0]} s1e3`];
  if (options.episodeSearch) searchExamples.push(options.episodeSearch);
  for (const term of searchExamples) {
    const requestCount = requests.length, response = waitDiscovery('grouped', term);
    await search.fill(term); const result = await (await response).json();
    expect(result.items.length).toBeGreaterThan(0); expect(result.items.every(row => row.path.length <= 2)).toBe(true);
    await expect(candidates.locator('[data-scope]').first()).toBeVisible();
    const newReadRequests = requests.slice(requestCount).filter(request => request.path.startsWith('/api/v1/tv/'));
    expect(newReadRequests.filter(request => request.path.includes('/discover')).length).toBe(1);
    expect(newReadRequests.some(request => request.query.has('titleKey'))).toBe(false);
    expect(await selectedKeys()).toEqual(selected);
  }
  await take('discovery-search-path-desktop');
  await page.setViewportSize({ width: 390, height: 844 }); await take('discovery-search-path-mobile', candidates); await page.setViewportSize(viewport);
  // Exact scoped overview has no browser tree, no eager evidence calls, and no child root actions.
  await view.selectOption('episodes'); await search.fill(`${root.title} s1e1`);
  const detailButton = candidates.locator('.tv-title-button').first();
  await expect(detailButton).toBeVisible(); const evidenceBefore = requests.filter(request => /\/(viewers|files|history|requesters)(\/|$)/.test(request.path)).length;
  const overviewResponse = page.waitForResponse(response => response.url().includes('/scopes/') && response.url().includes('/overview'));
  await detailButton.click(); const overview = await (await overviewResponse).json();
  const dialog = page.getByRole('dialog'); await expect(dialog.getByRole('button', { name: 'Close dialog', exact: true })).toBeFocused();
  await expect(dialog.locator('tv-browse-list, tv-hierarchy')).toHaveCount(0); await expect(dialog.getByRole('combobox', { name: /view/i })).toHaveCount(0);
  expect(overview.scope.kind).toBe('episode'); expect(overview.item.key).toBe(overview.scope.key); expect(overview.item.key).not.toBe(root.key);
  expect(await page.evaluate(() => document.querySelector('lensarr-app').media.state.overview.item.key)).toBe(overview.scope.key);
  expect(requests.filter(request => /\/(viewers|files|history|requesters)(\/|$)/.test(request.path)).length).toBe(evidenceBefore);
  await expect(dialog.getByRole('button', { name: 'Preserve this title', exact: true })).toHaveCount(0);
  await take('discovery-episode-overview-desktop');
  await dialog.locator('[data-evidence="viewers"] > summary').click(); await expect(dialog.getByRole('navigation', { name: 'Viewers pages', exact: true })).toBeVisible();
  await dialog.locator('[data-evidence="history"] > summary').click(); const records = dialog.locator('tv-playback-history');
  await expect(records.getByRole('combobox', { name: 'Episode history period', exact: true })).toHaveValue('');
  await expect(records.locator('.tv-playback-row').first()).toBeVisible();
  if (options.fixture) { await expect(records.locator('.tv-playback-row')).toHaveCount(2); await expect(records.locator('.tv-playback-list')).toContainText('2023'); }
  await take('discovery-history-desktop');
  await page.setViewportSize({ width: 390, height: 844 }); await take('discovery-episode-overview-mobile', dialog.locator('media-detail')); await take('discovery-history-mobile', records.locator('.tv-playback-row').first()); await page.setViewportSize(viewport);
  await dialog.locator('[data-evidence="files"] > summary').click(); await expect(dialog.getByRole('navigation', { name: 'Files pages', exact: true })).toBeVisible();
  await page.keyboard.press('Escape'); await expect(detailButton).toBeFocused();
  // Preserve the existing lifecycle: selected episode -> notices -> ready -> fresh typed final review; do not execute.
  await candidates.getByRole('button', { name: 'Clear selection', exact: true }).click();
  const first = candidates.locator('[data-scope] input[type=checkbox]').first(); await first.check(); await expect(first).toBeChecked();
  const createdResponse = page.waitForResponse(response => response.request().method() === 'POST' && new URL(response.url()).pathname.endsWith('/cleanup/batches') && response.status() === 200);
  await candidates.getByRole('button', { name: 'Create draft', exact: true }).click(); const created = await (await createdResponse).json();
  const plan = page.locator(`[aria-labelledby="plan-${created.id}"]`); await plan.getByRole('button', { name: 'Prepare notices', exact: true }).click();
  await dialog.getByLabel('Wait after notices (days)', { exact: true }).fill('0'); await dialog.getByRole('button', { name: 'Prepare notices', exact: true }).click(); await expect(dialog).not.toBeVisible();
  // Force the selected batch off the bounded selector page; the populated notice must retain its exact context.
  let selectedOmitted = false;
  const otherBatch = async route => {
    const request = route.request();
    if (request.method() !== 'GET' || new URL(page.url()).hash !== '#reports') return route.continue();
    selectedOmitted = true;
    return route.fulfill({ json: { items: [{ ...created, id: 'other-selector-plan', name: 'Different plan', status: 'notices' }], hasMore: true, nextCursor: 'unused-selector-cursor', pageSize: 24 } });
  };
  await page.route('**/api/v1/cleanup/batches?*', otherBatch);
  const noticeResponse = page.waitForResponse(response => new URL(response.url()).pathname.endsWith('/reports/' + created.id + '/preview') && response.status() === 200);
  await plan.getByRole('button', { name: 'Review and export notices', exact: true }).click();
  const noticePage = await (await noticeResponse).json();
  expect(noticePage.items.every(report => report.batchId === created.id && report.batchRevision === created.revision)).toBe(true);
  await expect.poll(() => selectedOmitted).toBe(true);
  await expect(page.getByRole('combobox', { name: 'Report batch', exact: true })).toHaveValue(created.id);
  await expect(page.getByText('Planned episodes (1)', { exact: true }).first()).toBeVisible();
  await page.getByText('Planned episodes (1)', { exact: true }).first().click();
  await expect(page.getByRole('combobox', { name: 'Report batch', exact: true }).locator('option:checked')).toContainText(created.name);
  await page.screenshot({ path: path.join(artifactPath, 'tv-notices-desktop.png'), fullPage: true });
  await page.unroute('**/api/v1/cleanup/batches?*', otherBatch);
  await page.getByRole('link', { name: 'Back to plans', exact: true }).click();
  await page.getByRole('button', { name: /^Active plans/ }).click();
  await plan.getByRole('button', { name: 'Confirm external notices', exact: true }).click();
  await dialog.getByLabel('Type NOTICES SENT to confirm', { exact: true }).fill('NOTICES SENT');
  await dialog.getByRole('button', { name: 'Confirm', exact: true }).click();
  await expect.poll(async () => (await (await page.request.get(url + '/api/v1/cleanup/summary')).json()).counts.ready, { timeout: 15000 }).toBeGreaterThan(0);
  await page.reload(); await page.getByRole('button', { name: /^Active plans/ }).click();
  const ready = page.locator(`[aria-labelledby="plan-${created.id}"]`);
  const review = ready.getByRole('button', { name: 'Review deletion', exact: true });
  await review.click();
  await expect(dialog.getByText('Selected episode', { exact: false }).first()).toBeVisible();
  await expect(dialog.getByRole('button', { name: 'Simulate reviewed cleanup', exact: true })).toBeDisabled();
  await dialog.getByText('Review 1 file/version addresses', { exact: true }).first().click();
  await page.screenshot({ path: path.join(artifactPath, 'tv-final-review-desktop.png'), fullPage: true });
  await page.setViewportSize({ width: 390, height: 844 });
  await dialog.getByLabel('Type DELETE MEDIA to confirm', { exact: true }).scrollIntoViewIfNeeded();
  await page.screenshot({ path: path.join(artifactPath, 'tv-final-review-mobile.png') });
  await dialog.getByRole('button', { name: 'Back to plan', exact: true }).scrollIntoViewIfNeeded();
  await page.screenshot({ path: path.join(artifactPath, 'tv-final-review-mobile-bottom.png') });
  await dialog.getByLabel('Type DELETE MEDIA to confirm', { exact: true }).fill('DELETE MEDIA');
  await expect(dialog.getByRole('button', { name: 'Simulate reviewed cleanup', exact: true })).toBeEnabled();
  await page.keyboard.press('Escape'); await expect(review).toBeFocused();
  await ready.getByRole('button', { name: 'Cancel plan', exact: true }).click();
  await dialog.getByRole('button', { name: 'Cancel plan', exact: true }).click();
  await page.setViewportSize(viewport);
  await page.setViewportSize(viewport);
  await page.getByRole('link', { name: 'Media library', exact: true }).click();
  const libraryView = page.getByRole('combobox', { name: 'Media library view', exact: true });
  for (const mode of ['seasons', 'episodes']) { await libraryView.selectOption(mode); await expect(libraryView).toHaveValue(mode); await expect(page.locator('library-page .tv-browser-row').first()).toBeVisible(); }
  await page.getByRole('combobox', { name: 'Media type', exact: true }).selectOption('movie');
  await expect(libraryView).toHaveValue('grouped'); await expect(page.locator('library-page .tv-browser-row').first()).toBeVisible();
  const controls = await page.locator('library-page .tv-filter-control input, library-page .tv-filter-control select').evaluateAll(elements => elements.map(element => { const rect = element.getBoundingClientRect(); return { top: rect.top, height: rect.height }; }));
  expect(controls.every(control => Math.abs(control.height - 40) < 1)).toBe(true); expect(Math.max(...controls.map(control => control.top)) - Math.min(...controls.map(control => control.top))).toBeLessThan(1);
  page.off('request', observe); console.log(JSON.stringify({ tvDiscovery: 'passed', requests: requests.length, certificationRequests: certificates() }));
};
