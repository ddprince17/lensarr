const { chromium, expect } = require('../../src/DavidHome.Lensarr/Frontend/node_modules/@playwright/test');
(async () => {
  const browser = await chromium.launch({ executablePath: process.env.LENSARR_CHROME_PATH || '/usr/bin/google-chrome', headless: true, args: ['--no-sandbox'] });
  try {
    for (const viewport of [{ width: 1440, height: 1000 }, { width: 390, height: 844 }]) {
      const context = await browser.newContext({ viewport });
      await context.addCookies(JSON.parse(process.env.LENSARR_TEST_COOKIES));
      const page = await context.newPage();
      for (const run of ['cold', 'repeat']) {
        const started = performance.now();
        await (run === 'repeat' ? page.reload() : page.goto(process.env.LENSARR_TEST_URL + '/#reports'));
        const batch = page.getByLabel('Report batch');
        await expect(batch.locator('option').filter({ hasText: 'Two movie report · Notices' })).toHaveCount(1);
        const navigationMs = performance.now() - started;
        const planStarted = performance.now();
        await batch.selectOption({ label: 'Two movie report · Notices' });
        const recipient = page.locator('.report-select').filter({ hasText: '2 other' }).first();
        await expect(recipient).toBeVisible();
        const planSelectionMs = performance.now() - planStarted;
        const recipientStarted = performance.now();
        await recipient.click();
        await expect(page.locator('.report-paper')).toContainText('Other planned items');
        await expect(page.locator('.report-paper').locator('.report-item')).toHaveCount(2);
        await page.evaluate(() => new Promise(resolve => requestAnimationFrame(() => requestAnimationFrame(resolve))));
        const recipientSelectionMs = performance.now() - recipientStarted;
        expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(true);
        const requests = await page.evaluate(() => performance.getEntriesByType('resource').filter(entry => entry.name.includes('/api/')).map(entry => ({
          path: new URL(entry.name).pathname, durationMs: entry.duration,
          requestToFirstByteMs: entry.responseStart - entry.requestStart,
          transferMs: entry.responseEnd - entry.responseStart, payloadBytes: entry.decodedBodySize
        })));
        const endToEndMs = performance.now() - started;
        console.log(JSON.stringify({ viewport, run, navigationMs, planSelectionMs, recipientSelectionMs, endToEndMs,
          requestCount: requests.length, requests, serverSerialization: 'included in request-to-first-byte; not separately instrumented' }));
        expect(endToEndMs).toBeLessThan(1000);
        expect(navigationMs).toBeLessThan(1000);
        expect(planSelectionMs).toBeLessThan(1000);
        expect(recipientSelectionMs).toBeLessThan(1000);
      }
      await context.close();
    }
  } finally {
    await browser.close();
  }
})().catch(error => { console.error(error); process.exit(1); });
