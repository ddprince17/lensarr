const { chromium, expect } = require('../../src/DavidHome.Lensarr/Frontend/node_modules/@playwright/test');
(async () => {
  const browser = await chromium.launch({ executablePath: process.env.LENSARR_CHROME_PATH || '/usr/bin/google-chrome', headless: true, args: ['--no-sandbox'] });
  try {
    const page = await browser.newPage({ viewport: { width: 1440, height: 1000 } });
    const errors = [], certifications = [], preparation = [], clicks = [], apiRequests = [];
    const origin = process.env.LENSARR_TEST_URL;
    page.on('pageerror', error => errors.push(error.message));
    page.on('request', request => {
      if (new URL(request.url()).pathname.startsWith('/api/')) apiRequests.push(request.url());
      if (/\/scopes\/[^/]+\/preview|\/cleanup\/selections\/preview/.test(request.url())) certifications.push(request.url());
    });
    page.on('requestfinished', async request => {
      if (request.url().includes('/tv/discover/preview')) {
        const timing = request.timing();
        preparation.push({ ms: Math.round(timing.responseEnd), url: new URL(request.url()).pathname });
      }
    });
    const selected = () => page.evaluate(() => [...document.querySelector('lensarr-app').cleanup.state.selected]);
    const summary = () => page.evaluate(() => ({
      episodes: document.querySelector('lensarr-app').cleanup.partialEpisodeCount,
      keys: [...document.querySelector('lensarr-app').cleanup.state.selected],
    }));
    const paintClick = async (locator) => {
      await locator.focus();
      const requestsBefore = apiRequests.length;
      const measured = await locator.evaluate(async (element) => {
        const started = performance.now();
        element.click();
        const immediate = document.querySelector('lensarr-app').cleanup.partialEpisodeCount;
        await new Promise(resolve => requestAnimationFrame(() => requestAnimationFrame(resolve)));
        return { ms: performance.now() - started, immediate };
      });
      expect(apiRequests.slice(requestsBefore)).toEqual([]);
      clicks.push(measured);
      return measured;
    };
    await page.goto(origin);
    await page.getByLabel('Username', { exact: true }).fill('history-browser');
    await page.getByLabel('Password', { exact: true }).fill('synthetic-history-password');
    await page.getByRole('button', { name: 'Sign in', exact: true }).click();
    await page.goto(origin + '/#cleanup');
    await page.getByRole('checkbox', { name: 'Include never-played titles', exact: true }).check();
    await page.getByRole('button', { name: 'Refresh preview', exact: true }).click();
    await page.evaluate(() => clearInterval(document.querySelector('lensarr-app').timer));
    const candidates = page.getByRole('region', { name: 'Cleanup candidates', exact: true });
    const view = candidates.getByLabel('Cleanup view', { exact: true });
    const search = candidates.getByLabel('Search cleanup titles', { exact: true });
    const selection = candidates.locator('.cleanup-selection-summary');
    await expect(candidates.locator('[data-scope="series-0000"]')).toHaveCount(0);
    const valid = candidates.locator('[data-scope="series-0001"]');
    await expect(valid).toBeVisible();
    await expect(candidates.locator('.tv-browse-caption')).toContainText('2 matches');
    expect(certifications).toHaveLength(0);
    // A valid closed parent cannot grant action proof to its shared-file children.
    await search.fill('Shared Bay');
    const sharedRoot = candidates.locator('[data-scope="series-0002"]');
    await expect(sharedRoot).toBeVisible();
    expect((await paintClick(sharedRoot.locator(':scope > .tv-browser-row > input'))).immediate).toBe(31);
    await candidates.getByLabel('Show ineligible titles', { exact: true }).check();
    await view.selectOption('episodes');
    const sharedChild = candidates.locator('[data-scope="series-0002~tv~0:1"]');
    await expect(sharedChild).toContainText('unselected episodes or copies');
    await expect(sharedChild.locator('input')).toBeChecked();
    await expect(sharedChild.locator('input')).toBeDisabled();
    const independentChild = candidates.locator('[data-scope="series-0002~tv~0:3"] input');
    await expect(independentChild).toBeEnabled();
    expect((await paintClick(independentChild)).immediate).toBe(31);
    await expect(independentChild).toBeChecked();
    expect(await selected()).toEqual(['series-0002']);
    await expect(page.locator('.toast')).toContainText('No selection was changed');
    await candidates.getByRole('button', { name: 'Clear selection', exact: true }).click();
    await candidates.getByLabel('Show ineligible titles', { exact: true }).uncheck();
    await view.selectOption('grouped');
    await search.fill('');
    await expect(valid).toBeVisible();
    const whole = valid.locator(':scope > .tv-browser-row > input');
    expect((await paintClick(whole)).immediate).toBe(31);
    await expect(selection).toContainText('31 episodes selected');
    await expect(page.getByRole('dialog')).toHaveCount(0);
    expect(certifications).toHaveLength(0);
    // Keyboard toggles the same prepared proof, without a pending validation state.
    await whole.focus(); await page.keyboard.press('Space');
    await expect(whole).not.toBeChecked();
    expect((await summary()).episodes).toBe(0);
    await page.keyboard.press('Space'); await expect(whole).toBeChecked();
    // Disclosures are page reads, while selection remains frozen.
    await valid.getByRole('button', { name: 'Expand seasons in Harbor', exact: true }).click();
    const season = candidates.locator('[data-scope="series-0001~tv~0"]');
    await expect(season).toBeVisible();
    await season.getByRole('button', { name: 'Expand Specials', exact: true }).click();
    const first = candidates.locator('[data-scope="series-0001~tv~0:1"]');
    await expect(first).toBeVisible();
    const rails = await Promise.all([valid, season, first].map(row => row.locator(':scope > .tv-browser-row').evaluate(element => ({
      check: element.querySelector('input').getBoundingClientRect().left,
      disclosure: element.querySelector('.tv-disclosure,.tv-disclosure-space').getBoundingClientRect().left,
    }))));
    expect(Math.max(...rails.map(rail => rail.check)) - Math.min(...rails.map(rail => rail.check))).toBeLessThan(1);
    expect(rails.every(rail => rail.check < rail.disclosure)).toBe(true);
    expect((await paintClick(first.locator(':scope > .tv-browser-row > input'))).immediate).toBe(30);
    const frozen = await selected();
    expect(frozen).toHaveLength(30);
    expect(frozen).not.toContain('series-0001');
    await valid.getByRole('button', { name: 'Collapse seasons in Harbor', exact: true }).click();
    expect(await selected()).toEqual(frozen);
    await search.fill('Show 0002');
    await expect(candidates.locator('[data-scope="series-0001"]')).toHaveCount(0);
    expect(await selected()).toEqual(frozen);
    await search.fill('');
    await expect(valid).toBeVisible();
    await candidates.getByLabel('Show ineligible titles', { exact: true }).check();
    const protectedRow = candidates.locator('[data-scope="series-0000"]');
    await expect(protectedRow).toContainText('Protected by an active preservation rule');
    await expect(protectedRow.locator('input[type=checkbox]').first()).toBeDisabled();
    await search.fill('Show 0000');
    await view.selectOption('episodes');
    await expect(candidates.locator('[data-scope^="series-0000~tv~"] input[type=checkbox]').first()).toBeDisabled();
    await candidates.getByLabel('Show ineligible titles', { exact: true }).uncheck();
    await expect(candidates.locator('[data-scope^="series-0000~tv~"]')).toHaveCount(0);
    await search.fill('');
    await expect(candidates.locator('.tv-browse-caption')).toContainText('60 matches');
    const pager = candidates.getByRole('navigation', { name: 'Episodes pages', exact: true });
    await pager.getByRole('button', { name: 'Next', exact: true }).click();
    await expect(pager).toContainText('Page 2');
    expect(await selected()).toEqual(frozen);
    await candidates.getByRole('button', { name: 'Clear selection', exact: true }).click();
    const bulk = candidates.getByRole('checkbox', { name: 'Select episodes on this page', exact: true });
    expect((await paintClick(bulk)).immediate).toBe(24);
    await expect(selection).toContainText('24 episodes selected');
    const pageSelection = await selected();
    await pager.getByRole('button', { name: 'Previous', exact: true }).click();
    await expect(pager).toContainText('Page 1');
    expect(await selected()).toEqual(pageSelection);
    await expect(selection).toContainText('24 selected targets not shown');
    // A stale cursor error never rewrites the selection.
    const stale = route => new URL(route.request().url()).searchParams.has('cursor')
      ? route.fulfill({ status: 409, json: { error: 'Library changed' } }) : route.continue();
    await page.route('**/api/v1/tv/discover/preview?*', stale);
    await pager.getByRole('button', { name: 'Next', exact: true }).click();
    await expect(candidates.getByRole('alert')).toContainText('The library changed. Reload this list.');
    expect(await selected()).toEqual(pageSelection);
    await page.unroute('**/api/v1/tv/discover/preview?*', stale);
    await candidates.getByRole('button', { name: 'Reload list', exact: true }).click();
    await expect(pager).toContainText('Page 1');
    // A superseded in-flight search cannot overwrite its replacement.
    let release, began;
    const gate = new Promise(resolve => { release = resolve; });
    const started = new Promise(resolve => { began = resolve; });
    const hold = async route => {
      if (new URL(route.request().url()).searchParams.get('search') !== 'Show 0002') return route.continue();
      const response = await route.fetch(); began(); await gate;
      await route.fulfill({ response });
    };
    await page.route('**/api/v1/tv/discover/preview?*', hold);
    await search.fill('Show 0002'); await started;
    await search.fill('Harbor');
    await expect(candidates.locator('.tv-browse-caption')).toContainText('31 matches');
    release();
    await expect(candidates.locator('[data-scope^="series-0002~tv~"]')).toHaveCount(0);
    expect(await selected()).toEqual(pageSelection);
    await page.unroute('**/api/v1/tv/discover/preview?*', hold);
    for (const width of [390, 320]) {
      await page.setViewportSize({ width, height: 844 });
      expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(true);
      await candidates.getByRole('button', { name: 'Clear selection', exact: true }).click();
      expect((await paintClick(bulk)).immediate).toBe(24);
      await expect(selection).toContainText('24 episodes selected');
      await page.screenshot({ path: `/tmp/lensarr21-cleanup-mobile-${width}.png`, fullPage: true });
    }
    await page.setViewportSize({ width: 1440, height: 1000 });
    await page.screenshot({ path: '/tmp/lensarr21-cleanup-desktop.png', fullPage: true });
    expect(certifications).toHaveLength(0);
    await expect(candidates.getByText(/^Checking (series|season|episode)/)).toHaveCount(0);
    expect(errors).toEqual([]);
    const realPreparation = preparation.slice();
    await require('./cleanup-candidates.cjs')(page, '/tmp/lensarr21-browser-fixture');
    console.log(JSON.stringify({ hiddenBeforePaging: true, reasonsVisible: true, zeroClickRequests: true,
      frozenMembership: true, keyboard: true, staleCursorAndAbortedSearch: true, preparation: realPreparation, clickToPaint: clicks, jsErrors: errors }));
  } finally { await browser.close(); }
})().catch(error => { console.error(error); process.exitCode = 1; });
