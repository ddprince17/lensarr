const path = require('node:path');
const { expect } = require('../../src/DavidHome.Lensarr/Frontend/node_modules/@playwright/test');
const cancelSafeRoute = require('./cancel-safe-route.cjs');

module.exports = async function verifyResponsiveTables(page, artifactPath) {
  const originalUrl = page.url();
  const viewport = page.viewportSize();
  const originalTheme = await page.locator('html').getAttribute('data-theme');
  const origin = new URL(originalUrl).origin;
  const title = "Claw and Hoarder: Special Ricktim's Morty — The Unnecessarily Long Extended Edition";
  const identifier = 'UnbrokenExternalIdentifier'.repeat(8);
  const name = 'Alex Morgan with a very long display name';
  const at = '2026-10-23T18:30:00Z';
  const time = { hours: 7.4, knownHours: 4, estimatedHours: 3.4, estimatedPlays: 12,
    activityEstimatedHours: 3.4, activityEstimatedPlays: 12, missingDurationPlays: 2,
    source: 'Measured sessions and Jellyfin playback activity estimates (elapsed time; includes pauses)' };
  const media = (item, index) => ({ ...item, title: index === 1 ? identifier : title,
    watchHours: time.hours, watchTime: time, nativeHistoryPlays: 14, recordedPlays: 20,
    providerPlayCount: 43, posterUrl: null });
  const cursorPage = (items, route) => ({ items, hasMore: false, nextCursor: null,
    pageSize: Number(new URL(route.request().url()).searchParams.get('pageSize') || 24) });
  const library = async route => {
    const response = await route.fetch(), data = await response.json();
    await route.fulfill({ response, json: { ...data, ...cursorPage(data.items.slice(0, 3).map((row, index) => ({ ...row, title: media(row.item, index).title, displayTitle: media(row.item, index).title, item: media(row.item, index) })), route) } });
  };
  const overview = async route => {
    const response = await route.fetch(), data = await response.json();
    await route.fulfill({ response, json: { ...data, item: media(data.item, 0) } });
  };
  const watchers = route => route.fulfill({ json: cursorPage([name, identifier].map((value, index) => ({
    personId: `layout-viewer-${index}`, name: value, plays: 6, nativeHistoryPlays: 14,
    recordedPlays: 20, providerPlayCount: 43, watchHours: time.hours, watchTime: time,
    lastPlayedAt: at,
  })), route) });
  const people = async route => {
    const response = await route.fetch();
    const data = await response.json();
    await route.fulfill({ response, json: { ...data, ...cursorPage(data.items.slice(0, 2), route) } });
  };
  const activity = async route => {
    const response = await route.fetch();
    const data = await response.json();
    const items = [title, identifier, 'Turning Red'].map((value, index) => ({
      id: `layout-watch-${index}`, title: value, seriesTitle: index < 2 ? title : null,
      kind: index < 2 ? 'episode' : 'movie', startedAt: at,
      mediaServer: index < 2 ? 'plex' : 'jellyfin', provider: index < 2 ? 'tautulli' : 'jellyfin',
      evidence: 'detailedSession', qualified: true, watchTime: time,
    }));
    await route.fulfill({ response, json: { ...data, activity: cursorPage(items, route) } });
  };
  const exceptions = route => route.fulfill({ json: cursorPage([{
    id: 'layout-preservation', name: title, prompt: `${title} ${identifier}`, itemKeys: ['layout-title'],
    createdBy: identifier, expiresAt: at,
  }], route) });
  const accounts = async route => {
    const response = await route.fetch();
    const data = await response.json();
    await route.fulfill({ response, json: cursorPage(data.items.slice(0, 1).map(item => ({
      ...item, username: identifier, personName: name,
    })), route) });
  };
  const audit = route => route.fulfill({ json: cursorPage([{
    id: 'layout-audit', at, actor: identifier, action: `update-${identifier}`, detail: `${title} ${identifier}`,
  }], route) });
  const sync = async route => {
    const response = await route.fetch();
    const data = await response.json();
    await route.fulfill({ response, json: { ...data, history: { ...data.history,
      items: data.history.items.slice(0, 2).map(item => ({ ...item,
        connectionName: identifier, requestedBy: name,
      })),
    } } });
  };
  const requests = route => route.fulfill({ json: cursorPage([{
    id: 'layout-request', personId: 'layout-person', personName: name, batchId: 'layout-batch',
    itemKey: 'layout-title', reason: `${title} ${identifier}`, status: 'pending', createdAt: at,
  }], route) });
  const deliveries = route => route.fulfill({ json: cursorPage([{
    id: 'layout-delivery', recipient: `${identifier}@example.test`, status: 'failed', sentAt: at,
    error: `Email delivery could not be completed. ${identifier}`,
  }], route) });
  const routes = [
    ['**/api/v1/tv/discover?*', library], ['**/api/v1/tv/*/scopes/*/overview?*', overview], ['**/api/v1/tv/*/scopes/*/viewers?*', watchers],
    ['**/api/v1/people/browse?*', people], ['**/api/v1/people/*/activity?*', activity],
    ['**/api/v1/tv/discover/preview?*', library], ['**/api/v1/exceptions?*', exceptions],
    ['**/api/v1/accounts?*', accounts], ['**/api/v1/audit?*', audit], ['**/api/v1/sync?*', sync],
    ['**/api/v1/keep-requests?*', requests], ['**/api/v1/reports/deliveries?*', deliveries],
  ].map(([pattern, handler]) => [pattern, cancelSafeRoute(handler)]);
  for (const [pattern, handler] of routes) await page.route(pattern, handler);

  // Check actual scroll extents, including each cell: hiding overflow would not pass.
  const fits = async table => {
    await expect(table.locator('tbody tr').first()).toBeVisible();
    await expect(async () => {
      const overflow = await table.evaluate(element => {
        const wrapper = element.closest('.table-wrap');
        const dialog = element.closest('[role="dialog"]');
        return {
          wrapper: wrapper.scrollWidth - wrapper.clientWidth,
          cells: [...element.querySelectorAll('th, td')].filter(cell => cell.scrollWidth > cell.clientWidth + 1).map(cell => cell.textContent.trim().slice(0, 80)),
          squeezedPosters: [...element.querySelectorAll('.poster-small')].filter(poster => Math.abs(poster.getBoundingClientRect().width - 34) > 1).length,
          dialog: dialog ? dialog.scrollWidth - dialog.clientWidth : 0,
          page: document.documentElement.scrollWidth - innerWidth,
        };
      });
      expect(overflow).toEqual({ wrapper: 0, cells: [], squeezedPosters: 0, dialog: 0, page: 0 });
    }).toPass({ timeout: 3000 });
  };
  const screenshot = name => page.screenshot({ path: path.join(artifactPath, name), fullPage: true, animations: 'disabled' });
  const table = name => page.getByRole('table', { name, exact: true });
  const desktopWidths = async target => {
    for (const width of [1440, 1280, 1024]) {
      await page.setViewportSize({ width, height: 1000 }); await fits(target);
    }
  };
  try {
    await page.setViewportSize({ width: 1440, height: 1000 });
    await page.goto(origin + '/#library'); await page.reload();
    const libraryList = page.locator('library-page .tv-row-list').first();
    const fitsRows = async target => {
      await expect(target.locator('.tv-browser-row').first()).toBeVisible();
      expect(await target.evaluate(element => ({ local: element.scrollWidth - element.clientWidth, page: document.documentElement.scrollWidth - innerWidth }))).toEqual({ local: 0, page: 0 });
    };
    for (const width of [1440, 1280, 1024]) { await page.setViewportSize({ width, height: 1000 }); await fitsRows(libraryList); }
    await page.setViewportSize({ width: 1440, height: 1000 }); await screenshot('responsive-library-desktop.png');
    await libraryList.locator('.tv-title-button').first().click();
    const dialog = page.getByRole('dialog');
    await dialog.locator('[data-evidence="viewers"] > summary').click();
    const viewers = table('Who watched');
    await fits(viewers);
    await viewers.locator('summary').first().click(); await fits(viewers);
    await viewers.evaluate(element => element.scrollIntoView({ block: 'center' }));
    await screenshot('responsive-viewers-desktop.png');
    await page.setViewportSize({ width: 390, height: 844 });
    await expect(async () => {
      expect(await viewers.evaluate(element => {
        const wrapper = element.closest('.table-wrap');
        wrapper.scrollLeft = wrapper.scrollWidth;
        return wrapper.scrollLeft;
      })).toBeGreaterThan(0);
      expect(await dialog.evaluate(element => element.scrollWidth - element.clientWidth)).toBe(0);
    }).toPass({ timeout: 3000 });
    await viewers.evaluate(element => { element.closest('.table-wrap').scrollLeft = 0; });
    await screenshot('responsive-viewers-mobile.png');
    await page.getByRole('button', { name: 'Close dialog', exact: true }).click();
    await page.setViewportSize({ width: 1440, height: 1000 });

    await page.goto(origin + '/#people');
    await page.locator('.person-card').first().getByRole('button', { name: 'View activity', exact: true }).click();
    await fits(table('Watch history')); await screenshot('responsive-watches-desktop.png');
    await page.setViewportSize({ width: 1024, height: 1000 }); await fits(table('Watch history'));
    await page.getByRole('button', { name: 'Close dialog', exact: true }).click();

    await page.goto(origin + '/#cleanup');
    const candidates = page.locator('cleanup-candidates .tv-row-list').first();
    for (const width of [1440, 1280, 1024, 390, 320]) { await page.setViewportSize({ width, height: 1000 }); await fitsRows(candidates); }
    await page.setViewportSize({ width: 1440, height: 1000 }); await screenshot('responsive-cleanup-desktop.png');
    await page.getByRole('button', { name: /Keep requests/ }).click(); await desktopWidths(table('Keep requests'));
    await page.goto(origin + '/#exceptions'); await desktopWidths(table('Preservation rules'));
    await page.goto(origin + '/#sync'); await desktopWidths(table('Import history'));
    await page.goto(origin + '/#settings');
    await page.getByRole('button', { name: 'Access & accounts', exact: true }).click(); await desktopWidths(table('Local accounts'));
    await page.getByRole('button', { name: 'Activity log', exact: true }).click(); await desktopWidths(table('Workspace activity'));
    // History tables require a currently selected active plan.
    const activePlan = cancelSafeRoute(route => route.fulfill({ json: cursorPage([{
      id: 'layout-batch', name: 'Responsive table plan', status: 'notices',
      createdAt: at, targets: [], noticeDays: 7, noticeRecipientIds: ['layout-person'],
      requireNotices: true,
    }], route) }));
    const preview = cancelSafeRoute(route => route.fulfill({ json: cursorPage([{
      report: {
        batchId: 'layout-batch', batchName: 'Responsive table plan', batchRevision: 1,
        personId: 'layout-person', name, email: 'layout@example.test', deleteAfter: null,
        noticeDays: 7, requested: [], other: [], warnings: [],
      },
      artwork: {},
    }], route) }));
    for (const [pattern, handler] of [
      ['**/api/v1/cleanup/batches?activity=active*', activePlan],
      ['**/api/v1/reports/layout-batch/preview?*', preview],
    ]) {
      routes.push([pattern, handler]);
      await page.route(pattern, handler);
    }
    await page.goto(origin + '/#reports');
    await expect(page.getByLabel('Report batch', { exact: true })).toHaveValue('layout-batch');
    await desktopWidths(table('Email acceptance')); await fits(table('Keep requests'));

    await page.goto(origin + '/#library');
    await page.setViewportSize({ width: 390, height: 844 });
    await fitsRows(libraryList); await screenshot('responsive-library-mobile.png');
    await page.setViewportSize({ width: 1440, height: 1000 });
    await page.evaluate(() => { document.documentElement.dataset.theme = 'dark'; });
    await fitsRows(libraryList); await screenshot('responsive-library-desktop-dark.png');
    console.log('Compact Library/Cleanup rows and remaining tables fit with long text; scoped viewer estimates expand without clipping.');
  } finally {
    if (await page.getByRole('dialog').isVisible()) await page.keyboard.press('Escape');
    for (const [pattern, handler] of routes) await page.unroute(pattern, handler);
    await page.setViewportSize(viewport);
    await page.evaluate(theme => {
      if (theme == null) delete document.documentElement.dataset.theme;
      else document.documentElement.dataset.theme = theme;
    }, originalTheme);
    await page.goto(originalUrl); await page.reload();
  }
};
