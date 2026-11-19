const { chromium, expect } = require('../../src/DavidHome.Lensarr/Frontend/node_modules/@playwright/test');

(async () => {
  let input = '';
  for await (const chunk of process.stdin) input += chunk;
  const data = JSON.parse(input);
  const browser = await chromium.launch({ executablePath: process.env.LENSARR_CHROME_PATH || '/usr/bin/google-chrome', headless: true, args: ['--no-sandbox'] });
  try {
    const context = await browser.newContext({ viewport: { width: 1440, height: 1000 }, reducedMotion: 'reduce' });
    const session = await (await context.request.get(`${data.origin}/api/v1/auth/session`)).json();
    expect((await context.request.post(`${data.origin}/api/v1/auth/login`, { headers: { 'X-CSRF-TOKEN': session.csrf }, data: { username: 'notice-admin', password: 'notice-test-password-123' } })).status()).toBe(200);
    const page = await context.newPage();
    await page.addInitScript(() => {
      window.__draftParse = [];
      const parse = JSON.parse;
      JSON.parse = function (...args) {
        const start = performance.now();
        try { return parse.apply(this, args); }
        finally { window.__draftParse.push({ start, end: performance.now() }); }
      };
    });
    const errors = [];
    let apiCount = 0;
    page.on('request', request => { if (new URL(request.url()).pathname.startsWith('/api/')) apiCount++; });
    page.on('pageerror', error => errors.push(error.message));
    const paint = () => page.evaluate(() => new Promise(resolve => requestAnimationFrame(() => requestAnimationFrame(resolve))));
    for (const width of [1440, 390, 320]) {
    await page.setViewportSize({ width, height: 1000 });
    for (const temperature of ['cold', 'repeat']) {
      const navigationStartCount = apiCount;
      const nav = performance.now();
      if (page.url() === 'about:blank') await page.goto(`${data.origin}/#cleanup`);
      else await page.reload();
      const candidates = page.getByRole('region', { name: 'Cleanup candidates', exact: true });
      await expect(page.getByRole('button', { name: 'Refresh preview', exact: true })).toBeEnabled();
      await page.waitForFunction(() => !!document.querySelector('cleanup-page')?.controller?.tvBrowse && !document.querySelector('cleanup-page').controller.tvBrowse.listing.state.loading);
      await paint();
      const navigationMs = performance.now() - nav;
      const navigationApiRequests = apiCount - navigationStartCount;
      const toggleStartCount = apiCount;
      const toggle = performance.now();
      await page.getByRole('checkbox', { name: 'Include never-played titles', exact: true }).check();
      await page.getByRole('button', { name: 'Refresh preview', exact: true }).click();
      await page.waitForFunction(() => document.querySelector('cleanup-page').controller.tvBrowse.state.totalCount === 441 && !document.querySelector('cleanup-page').controller.tvBrowse.listing.state.loading);
      await paint();
      const toggleMs = performance.now() - toggle;
      const toggleApiRequests = apiCount - toggleStartCount;
      const selection = await page.evaluate(async () => {
        const controller = document.querySelector('cleanup-page').controller;
        const browse = controller.tvBrowse;
        await browse.listing.resize(96);
        let selectionMs = 0;
        let requests = 0;
        const original = window.fetch;
        for (;;) {
          window.fetch = (...args) => { requests++; return original(...args); };
          const start = performance.now();
          controller.checkPageSelections(browse.listing.state.items, browse.state.revision, true);
          selectionMs += performance.now() - start;
          window.fetch = original;
          if (!browse.listing.state.hasMore) break;
          await browse.listing.navigate(1);
        }
        return { selectionMs, requests, selected: controller.state.selected.size };
      });
      expect(selection.selected).toBe(441);
      expect(selection.requests).toBe(0);
      const requests = [];
      const observe = request => { if (new URL(request.url()).pathname.startsWith('/api/')) requests.push(request); };
      page.on('request', observe);
      const post = page.waitForResponse(response => response.request().method() === 'POST' && new URL(response.url()).pathname === '/api/v1/cleanup/batches');
      await page.evaluate(() => { window.__draftParse = []; });
      const start = performance.now();
      await candidates.getByRole('button', { name: 'Create draft', exact: true }).click();
      const response = await post;
      expect(response.status()).toBe(200);
      const batch = await response.json();
      await expect(page.getByRole('region', { name: 'Active plans', exact: true }).locator('.cleanup-plan')).toHaveCount(1);
      await expect(page.getByRole('button', { name: 'Prepare notices', exact: true })).toBeEnabled();
      await paint();
      const usableMs = performance.now() - start;
      page.off('request', observe);
      const timing = response.request().timing();
      const sizes = await response.request().sizes();
      const parsing = await page.evaluate(() => ({ jsonParseMs: window.__draftParse.reduce((sum, item) => sum + item.end - item.start, 0), lastParseToUsableMs: window.__draftParse.length ? performance.now() - window.__draftParse.at(-1).end : null }));
      const resources = await page.evaluate(() => performance.getEntriesByType('resource').filter(entry => entry.name.includes('/cleanup/batches')).map(entry => ({ duration: entry.duration, transferSize: entry.transferSize, encodedBodySize: entry.encodedBodySize, decodedBodySize: entry.decodedBodySize })));
      console.log(JSON.stringify({ width, temperature, navigationMs, navigationApiRequests, toggleMs, toggleApiRequests, selection, clickToUsableMs: usableMs, apiRequests: requests.length, postNetworkMs: timing.responseEnd - timing.requestStart, postHeadersMs: timing.responseStart - timing.requestStart, payloadBytes: sizes.responseBodySize, parsing, resources }));
      expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(true);
      if (process.env.LENSARR_CLEANUP_STRICT_LATENCY === '1') {
        expect(usableMs).toBeLessThan(1000);
        expect(navigationMs).toBeLessThan(1000);
        expect(toggleMs).toBeLessThan(1000);
      }
      await page.getByRole('button', { name: 'Prepare notices', exact: true }).click();
      const dialog = page.getByRole('dialog');
      await dialog.getByLabel('Wait after notices (days)').fill('7');
      await dialog.getByLabel('Email when this plan is ready for review').check();
      await dialog.getByLabel('Send reminder to').fill('admin@example.invalid');
      const noticeResponse = page.waitForResponse(response => response.url().endsWith('/prepare-notices'));
      const noticeRequestStart = apiCount;
      await page.evaluate(() => { window.__draftParse = []; });
      const noticeStart = performance.now();
      await dialog.getByRole('button', { name: 'Prepare notices', exact: true }).click();
      const prepared = await noticeResponse;
      expect(prepared.status()).toBe(200);
      await expect(page.getByRole('button', { name: 'Review and send notices', exact: true })).toBeEnabled();
      await paint();
      const noticeMs = performance.now() - noticeStart;
      const noticeTiming = prepared.request().timing();
      const noticeParsing = await page.evaluate(() => ({
        jsonParseMs: window.__draftParse.reduce((sum, item) => sum + item.end - item.start, 0),
        lastParseToUsableMs: window.__draftParse.length ? performance.now() - window.__draftParse.at(-1).end : null,
      }));
      console.log(JSON.stringify({ width, temperature, noticeMs, noticeParsing, requests: apiCount - noticeRequestStart,
        postNetworkMs: noticeTiming.responseEnd - noticeTiming.requestStart, bytes: (await prepared.request().sizes()).responseBodySize }));
      if (process.env.LENSARR_CLEANUP_STRICT_LATENCY === '1') expect(noticeMs).toBeLessThan(1000);
      const csrf = await (await context.request.get(`${data.origin}/api/v1/auth/session`)).json();
      expect((await context.request.post(`${data.origin}/api/v1/cleanup/batches/${batch.id}/cancel`, { headers: { 'X-CSRF-TOKEN': csrf.csrf } })).status()).toBe(200);
    }
    }
    expect(errors).toEqual([]);
  } finally {
    await browser.close();
  }
})().catch(error => { console.error(error); process.exitCode = 1; });
