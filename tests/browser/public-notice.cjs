const { chromium, expect } = require('../../src/DavidHome.Lensarr/Frontend/node_modules/@playwright/test');
const token = process.env.LENSARR_PUBLIC_TOKEN || '';
const mask = value => token ? String(value).replaceAll(token, '[private]') : String(value);
(async () => {
  const browser = await chromium.launch({ executablePath: process.env.LENSARR_CHROME_PATH || '/usr/bin/google-chrome', headless: true, args: ['--no-sandbox'] });
  try {
    const base = process.env.LENSARR_TEST_URL;
    const total = Number(process.env.LENSARR_PUBLIC_TOTAL);
    const mode = process.env.LENSARR_PUBLIC_MODE;
    const viewports = mode === 'large' ? [{ width: 1440, height: 1000 }, { width: 390, height: 844 }] :
      [{ width: Number(process.env.LENSARR_PUBLIC_WIDTH), height: Number(process.env.LENSARR_PUBLIC_HEIGHT) }];
    for (const viewport of viewports) {
      const context = await browser.newContext({ viewport });
      await context.addInitScript(secret => { history.replaceState(null, '', location.pathname + location.search + '#' + secret); }, token);
      const page = await context.newPage();
      let requests = [];
      page.on('request', request => {
        const url = new URL(request.url());
        expect(url.origin).toBe(new URL(base).origin);
        requests.push({ path: url.pathname, method: request.method() });
      });
      const paint = () => page.evaluate(() => new Promise(resolve => requestAnimationFrame(() => requestAnimationFrame(resolve))));
      const metrics = async (stage, run, started, requestStart) => {
        await paint();
        const elapsedMs = performance.now() - started;
        const reads = await page.evaluate(() => performance.getEntriesByType('resource').filter(entry => new URL(entry.name).pathname.endsWith('/notice/items')).map(entry => ({
          durationMs: entry.duration, ttfbMs: entry.responseStart - entry.requestStart,
          transferMs: entry.responseEnd - entry.responseStart, payloadBytes: entry.decodedBodySize,
          server: entry.serverTiming.map(timing => ({ name: timing.name, durationMs: timing.duration }))
        })));
        console.log(JSON.stringify({ viewport, run, stage, elapsedMs, requestCount: requests.length - requestStart, requests: requests.slice(requestStart), latestRead: reads.at(-1) }));
        expect(elapsedMs).toBeLessThan(1000);
      };
      for (const run of mode === 'large' || mode === 'waiting-cancel' ? ['cold', 'reload'] : ['cold']) {
        requests = [];
        let started = performance.now();
        await (run === 'reload' ? page.reload({ waitUntil: 'domcontentloaded' }) : page.goto(new URL('notice/', base).href, { waitUntil: 'domcontentloaded' }));
        await expect(page.locator('[data-notice-item]')).toHaveCount(10);
        await expect(page.locator('#notice-count')).toContainText(total + ' planned items');
        await metrics('navigation', run, started, 0);
        expect(new URL(page.url()).hash.length === 0).toBe(true);
        expect((await context.cookies()).length).toBe(0);
        await expect(page.locator('lensarr-app')).toHaveCount(0);
        expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(true);
        let requestStart = requests.length;
        started = performance.now();
        await page.getByRole('button', { name: 'Next', exact: true }).click();
        await expect(page.getByRole('status', { name: 'Planned item status', exact: true })).toContainText('Showing 11');
        await expect(page.locator('[data-notice-item]')).toHaveCount(Math.min(10, total - 10));
        await metrics('next-page', run, started, requestStart);
        await page.getByRole('button', { name: 'Previous', exact: true }).click();
        await expect(page.getByRole('status', { name: 'Planned item status', exact: true })).toContainText('Showing 1–10');
        await page.getByLabel('Search planned items').fill('Feature 01');
        requestStart = requests.length;
        started = performance.now();
        await page.getByRole('button', { name: 'Search', exact: true }).click();
        const matches = Math.min(10, total - 10);
        await expect(page.locator('[data-notice-item]')).toHaveCount(matches);
        await expect(page.getByRole('status', { name: 'Planned item status', exact: true })).toContainText('of ' + matches + ' matching');
        await metrics('global-search', run, started, requestStart);
        await page.getByLabel('Search planned items').fill('Feature');
        await page.getByRole('button', { name: 'Search', exact: true }).click();
        await expect(page.getByRole('status', { name: 'Planned item status', exact: true })).toContainText('Showing 1–10 of ' + total);
        await page.getByRole('button', { name: 'Next', exact: true }).click();
        await expect(page.getByRole('status', { name: 'Planned item status', exact: true })).toContainText('Showing 11');
        await page.getByRole('button', { name: 'Previous', exact: true }).click();
        await expect(page.getByRole('status', { name: 'Planned item status', exact: true })).toContainText('Showing 1–10');
        await page.getByLabel('Search planned items').fill('');
        await page.getByRole('button', { name: 'Search', exact: true }).click();
        await expect(page.locator('[data-notice-item]')).toHaveCount(10);
        requestStart = requests.length;
        started = performance.now();
        await page.getByLabel('Show planned items').selectOption('other');
        await expect(page.getByRole('status', { name: 'Planned item status', exact: true })).toContainText('Showing 1–10 of ' + total);
        await metrics('other-filter', run, started, requestStart);
        requestStart = requests.length;
        started = performance.now();
        await page.getByLabel('Show planned items').selectOption('related');
        await expect(page.locator('[data-notice-item]')).toHaveCount(0);
        await expect(page.locator('#notice-count')).toContainText('0 in this filter before search');
        await metrics('empty-related-filter', run, started, requestStart);
        await page.getByLabel('Show planned items').selectOption('all');
        await expect(page.locator('[data-notice-item]')).toHaveCount(10);
      }
      if (process.env.LENSARR_PUBLIC_SCREENSHOTS) {
        await page.screenshot({ path: process.env.LENSARR_PUBLIC_SCREENSHOTS + '/' + viewport.width + '-' + mode + '.png', fullPage: true });
      }
      if (mode !== 'large') {
        const admin = await browser.newContext();
        await admin.addCookies(JSON.parse(process.env.LENSARR_TEST_COOKIES));
        const post = async (route, data) => {
          const session = await admin.request.get(new URL('api/v1/auth/session', base).href);
          expect(session.ok()).toBe(true);
          const csrf = (await session.json()).csrf;
          const response = await admin.request.post(new URL(route, base).href, { headers: { 'X-CSRF-TOKEN': csrf }, data });
          expect(response.ok()).toBe(true);
        };
        const route = 'api/v1/cleanup/batches/' + process.env.LENSARR_PUBLIC_BATCH;
        await page.getByLabel('Search planned items').fill('unsubmitted refresh draft');
        await post(route + '/notices', { confirmation: 'NOTICES SENT' });
        if (mode === 'waiting-cancel') {
          await expect(page.locator('#notice-expiry')).toContainText('Available until');
          await expect(page.getByRole('status', { name: 'Planned item status', exact: true })).toContainText('No planned items match');
          await page.getByLabel('Search planned items').fill('');
          await expect(page.getByRole('status', { name: 'Planned item status', exact: true })).toContainText('Showing 1–10 of ' + total);
          await expect(page.locator('[data-notice-item]')).toHaveCount(10);
          await page.getByRole('button', { name: 'Next', exact: true }).click();
          await expect(page.getByRole('status', { name: 'Planned item status', exact: true })).toContainText('Showing 11');
          await post(route + '/cancel', {});
        }
        await expect(page.getByRole('status', { name: 'Planned item status', exact: true })).toContainText('invalid or has expired', { timeout: 3000 });
        await expect(page.locator('[data-notice-item]')).toHaveCount(0);
        await expect(page.locator('#notice-plan')).toBeEmpty();
        await page.reload({ waitUntil: 'domcontentloaded' });
        await expect(page.getByRole('status', { name: 'Planned item status', exact: true })).toContainText('invalid or has expired');
        await expect(page.locator('[data-notice-item]')).toHaveCount(0);
        await admin.close();
      }
      await context.close();
    }
  } finally {
    await browser.close();
  }
})().catch(error => { console.error(mask(error.stack || error)); process.exit(1); });
