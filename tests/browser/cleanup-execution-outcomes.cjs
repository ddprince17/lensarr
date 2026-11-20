const { chromium, expect } = require('../../src/DavidHome.Lensarr/Frontend/node_modules/@playwright/test');
(async () => {
  let input = '';
  for await (const chunk of process.stdin) input += chunk;
  const { origin } = JSON.parse(input);
  const browser = await chromium.launch({ executablePath: process.env.LENSARR_CHROME_PATH || '/usr/bin/google-chrome', headless: true, args: ['--no-sandbox'] });
  try {
    for (const width of [1440, 390, 320]) {
    const context = await browser.newContext({ reducedMotion: 'reduce' });
    const session = await (await context.request.get(`${origin}/api/v1/auth/session`)).json();
    expect((await context.request.post(`${origin}/api/v1/auth/login`, { headers: { 'X-CSRF-TOKEN': session.csrf }, data: { username: 'notice-admin', password: 'notice-test-password-123' } })).status()).toBe(200);
    const page = await context.newPage();
    const requests = [], responses = [], errors = [];
    page.on('pageerror', (e) => errors.push(e.message));
    page.on('request', (r) => { if (new URL(r.url()).pathname.startsWith('/api/')) requests.push(r); });
    page.on('response', (r) => { if (new URL(r.url()).pathname.startsWith('/api/v1/cleanup/batches')) responses.push(r); });
      await page.setViewportSize({ width, height: 1000 });
      for (const temperature of ['cold', 'repeat']) {
        const index = requests.length, responseIndex = responses.length, start = performance.now();
        await page.goto(`${origin}/#cleanup`);
        await expect(page.getByRole('button', { name: /^History/ })).toBeVisible();
        const navigationMs = performance.now() - start, historyStart = performance.now();
        await page.getByRole('button', { name: /^History/ }).click();
        const zero = page.locator('[aria-labelledby="plan-zero"]');
        await expect(zero).toContainText('No confirmed changes');
        await expect(zero).toContainText('0 titles with confirmed file deletion');
        await expect(zero).toContainText('441 skipped');
        await expect(page.locator('[aria-labelledby="plan-partial"]')).toContainText('Partial cleanup');
        await expect(page.locator('[aria-labelledby="plan-uncertain"]')).toContainText('Verification required');
        await page.evaluate(() => new Promise((r) => requestAnimationFrame(() => requestAnimationFrame(r))));
        const usableMs = performance.now() - start, historyMs = performance.now() - historyStart, usableUtc = Date.now();
        expect(usableMs).toBeLessThan(1000);
        const api = await Promise.all(responses.slice(responseIndex).map(async (r) => ({ bytes: (await r.body()).length, timing: r.request().timing() })));
        const afterResponseToUsableMs = Math.max(0, usableUtc - Math.max(...api.map((r) => r.timing.startTime + r.timing.responseEnd)));
        const detailResponseIndex = responses.length;
        const openStart = performance.now();
        await zero.locator('.cleanup-plan-details > summary').click();
        await expect(zero.locator('.cleanup-target')).toHaveCount(24);
        await expect(zero).toContainText('The failed check and provider were not recorded');
        await page.evaluate(() => new Promise((r) => requestAnimationFrame(() => requestAnimationFrame(r))));
        const openMs = performance.now() - openStart;
        expect(openMs).toBeLessThan(1000);
        const detailApi = await Promise.all(responses.slice(detailResponseIndex).map(async (r) => ({ bytes: (await r.body()).length, timing: r.request().timing() })));
        expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(true);
        expect(requests.slice(index).filter((r) => new URL(r.url()).pathname.includes('/cleanup/batches')).every((r) => r.method() === 'GET')).toBe(true);
        console.log(JSON.stringify({ width, temperature, navigationMs, historyMs, usableMs, afterResponseToUsableMs, openMs, requests: requests.length - index, api, detailApi }));
        if (process.env.LENSARR_OUTCOME_SCREENSHOT && width === 320 && temperature === 'repeat') {
          await zero.locator('h2').scrollIntoViewIfNeeded();
          await page.screenshot({ path: process.env.LENSARR_OUTCOME_SCREENSHOT });
        }
        await page.goto('about:blank');
      }
    expect(errors).toEqual([]);
    await context.close();
    }
  } finally { await browser.close(); }
})().catch((e) => { console.error(e); process.exitCode = 1; });
