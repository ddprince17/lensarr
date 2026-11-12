const { expect } = require('../../src/DavidHome.Lensarr/Frontend/node_modules/@playwright/test');
const { hit } = require('./discovery-fixture.cjs');
const cancelSafeRoute = require('./cancel-safe-route.cjs');

module.exports = async function verifyArtworkPagination(page) {
  const originalUrl = page.url();
  const origin = new URL(originalUrl).origin;
  const base = (await (await page.request.get(origin + '/api/v1/library?pageSize=1')).json()).items[0];
  const items = Array.from({ length: 288 }, (_, index) => ({ ...base,
    key: `artwork-pagination-${index}`, title: `Paging movie ${String(index + 1).padStart(3, '0')}`,
    posterUrl: `/api/v1/artwork/pagination-${index}`, protectedItem: false,
  }));
  const pending = new Map();
  let completed = 0, cancelled = 0, calls = 0;
  const image = Buffer.from('iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+a1ioAAAAASUVORK5CYII=', 'base64');
  const artwork = cancelSafeRoute(async route => {
    const request = route.request();
    calls++;
    let release;
    const gate = new Promise(resolve => { release = resolve; });
    pending.set(request, { release });
    try {
      await gate;
      if (!request.failure()) {
        await route.fulfill({ status: 200, contentType: 'image/png', body: image });
        completed++;
      }
    } finally {
      pending.delete(request);
    }
  });
  const failed = request => {
    if (pending.has(request)) { cancelled++; pending.get(request).release(); }
  };
  const library = route => {
    const q = new URL(route.request().url()).searchParams;
    const size = Number(q.get('pageSize') || 24), offset = Number(q.get('cursor') || 0);
    return route.fulfill({ json: { items: items.slice(offset, offset + size).map(item => hit(item)), totalCount: items.length, revision: 'images', pageSize: size,
      hasMore: offset + size < items.length, nextCursor: offset + size < items.length ? String(offset + size) : null } });
  };
  page.on('requestfailed', failed);
  await page.route('**/api/v1/artwork/pagination-*', artwork);
  await page.route('**/api/v1/tv/discover?*', library);
  try {
    await page.goto(origin + '/#library'); await page.reload();
    await expect(page.locator('library-page tv-browse-list > .tv-row-list > .tv-row-group')).toHaveCount(24);
    await page.getByLabel('Titles per page', { exact: true }).selectOption('96');
    await expect(page.locator('library-page tv-browse-list > .tv-row-list > .tv-row-group')).toHaveCount(96);
    const nav = page.getByRole('navigation', { name: 'Titles pages', exact: true });
    const next = nav.getByRole('button', { name: 'Next', exact: true });
    await next.scrollIntoViewIfNeeded();
    await expect.poll(() => pending.size).toBe(2);
    expect(completed).toBe(0);
    await next.focus(); await next.press('Enter');
    await expect(nav).toContainText('Page 2', { timeout: 3000 });
    await expect(page.locator('library-page tv-browse-list > .tv-row-list > .tv-row-group').first()).toContainText('Paging movie 097');
    await expect(next).toBeFocused();
    expect(completed).toBe(0);
    await expect.poll(() => pending.size).toBe(2);
    await next.click();
    await expect(nav).toContainText('Page 3', { timeout: 3000 });
    await expect(page.locator('library-page tv-browse-list > .tv-row-list > .tv-row-group')).toHaveCount(96);
    await expect(next).toBeDisabled();
    expect(completed).toBe(0);
    await expect.poll(() => cancelled).toBeGreaterThan(0);
    // Loading 288 titles in successive pages must not schedule all 288 images.
    expect(calls).toBeLessThan(24);

    await page.goto(origin + '/#people');
    await expect(page.locator('.person-card').first()).toBeVisible();
    await expect.poll(() => pending.size).toBe(0);
    expect(completed).toBe(0);
    console.log('96-title pagination and focus remain responsive with artwork held indefinitely; obsolete downloads cancel and offscreen images stay unscheduled.');
  } finally {
    for (const entry of pending.values()) entry.release();
    await page.unroute('**/api/v1/artwork/pagination-*', artwork);
    await page.unroute('**/api/v1/tv/discover?*', library);
    page.off('requestfailed', failed);
    await page.goto(originalUrl); await page.reload();
  }
};
