const fs = require('node:fs');
const { strictMode, summary, checkLatency } = require('./cleanup-load-budget.cjs');
const { chromium, expect } = require('../../src/DavidHome.Lensarr/Frontend/node_modules/@playwright/test');
(async () => {
  const strict = strictMode(process.env.LENSARR_CLEANUP_STRICT_LATENCY);
  const repetitions = Number(process.env.LENSARR_LOAD_SAMPLES || 10);
  const output = process.env.LENSARR_LOAD_OUTPUT || '/tmp/lensarr21-cleanup-load-browser.jsonl';
  const browser = await chromium.launch({ executablePath: process.env.LENSARR_CHROME_PATH || '/usr/bin/google-chrome', headless: true, args: ['--no-sandbox'] });
  const samples = [];
  const focus = process.env.LENSARR_LOAD_FOCUS || 'full';
  const concurrentImport = process.env.LENSARR_CLEANUP_CONCURRENT_IMPORT === '1';
  async function beginImport(page, phase = 'canonical') {
    if (!concurrentImport) return;
    const response = await page.request.post(process.env.LENSARR_TEST_URL + '/_cleanup-load-test/import?phase=' + phase);
    expect(response.ok()).toBe(true);
  }
  try {
    for (const width of [1440, 390]) {
      const page = await browser.newPage({ viewport: { width, height: 1000 }, reducedMotion: 'reduce', colorScheme: width < 900 ? 'dark' : 'light' });
      await page.addInitScript(() => {
        window.__loadJson = [];
        window.__loadObservations = [];
        const json = Response.prototype.json;
        Response.prototype.json = async function (...args) {
          const start = performance.now();
          try { return await json.apply(this, args); }
          finally { window.__loadJson.push({ path: new URL(this.url).pathname, start, end: performance.now() }); }
        };
        const text = Response.prototype.text;
        Response.prototype.text = async function (...args) {
          const start = performance.now();
          try { return await text.apply(this, args); }
          finally { window.__loadJson.push({ kind: 'body-text', path: new URL(this.url).pathname, start, end: performance.now() }); }
        };
        const parse = JSON.parse;
        JSON.parse = function (...args) {
          const start = performance.now();
          try { return parse.apply(this, args); }
          finally {
            if (typeof args[0] === 'string' && args[0].length > 10000) window.__loadJson.push({ kind: 'JSON.parse', characters: args[0].length, start, end: performance.now() });
          }
        };
        for (const type of ['longtask', 'layout-shift']) {
          if (PerformanceObserver.supportedEntryTypes.includes(type)) new PerformanceObserver(list => {
            window.__loadObservations.push(...list.getEntries().map(entry => ({ type, start: entry.startTime, duration: entry.duration, value: entry.value })));
          }).observe({ type, buffered: true });
        }
      });
      const requests = [], failed = [], errors = [];
      page.on('request', request => { if (new URL(request.url()).pathname.startsWith('/api/')) requests.push({ path: new URL(request.url()).pathname, url: request.url(), method: request.method() }); });
      page.on('requestfailed', request => failed.push({ path: new URL(request.url()).pathname, failure: request.failure()?.errorText }));
      page.on('pageerror', error => errors.push(error.message));
      await page.goto(process.env.LENSARR_TEST_URL);
      await page.getByLabel('Username', { exact: true }).fill('load-browser');
      await page.getByLabel('Password', { exact: true }).fill('synthetic-history-password');
      await page.getByRole('button', { name: 'Sign in', exact: true }).click();
      await expect(page.getByRole('heading', { name: 'A clearer view of your library', exact: true })).toBeVisible();
      const region = page.getByRole('region', { name: 'Cleanup candidates', exact: true });
      const preview = response => new URL(response.url()).pathname.endsWith('/tv/discover/preview');
      async function measure(name, locator, operation = 'click', option = '96') {
        await locator.scrollIntoViewIfNeeded();
        await locator.evaluate((element, event) => element.addEventListener(event, () => { window.__loadActionStart = performance.now(); }, { once: true, capture: true }), operation === 'select' ? 'change' : operation === 'fill' ? 'input' : 'click');
        const requestStart = requests.length, failureStart = failed.length;
        const responsePromise = page.waitForResponse(preview);
        if (operation === 'select') await locator.selectOption(option);
        else if (operation === 'fill') await locator.fill(option);
        else await locator.click();
        const response = await responsePromise;
        expect(response.ok()).toBe(true);
        const body = await response.json();
        expect(body.items.length).toBeGreaterThan(0);
        await page.waitForFunction(expected => {
          const app = document.querySelector('lensarr-app'), root = document.querySelector('cleanup-candidates');
          if (!app || !root || app.busy) return false;
          const list = [...root.querySelectorAll('tv-browse-list')].find(element => {
            const controller = element.controller;
            return controller?.state.revision === expected.revision && !controller.listing.state.loading && !controller.listing.state.error &&
              JSON.stringify(controller.listing.state.items.map(row => row.key)) === JSON.stringify(expected.keys);
          });
          if (!list) return false;
          const rows = [...list.querySelectorAll('.tv-row-group[data-scope]')].filter(row => row.closest('tv-browse-list') === list);
          return rows.length === expected.keys.length && expected.keys.every(key => rows.some(row => row.dataset.scope === key));
        }, { revision: body.revision, keys: body.items.map(item => item.key) });
        const painted = await page.evaluate(async expected => {
          await new Promise(resolve => requestAnimationFrame(() => requestAnimationFrame(resolve)));
          const app = document.querySelector('lensarr-app');
          const controller = [...document.querySelectorAll('cleanup-candidates tv-browse-list')].map(element => element.controller)
            .find(controller => controller.state.revision === expected.revision && JSON.stringify(controller.listing.state.items.map(row => row.key)) === JSON.stringify(expected.keys));
          return { ms: performance.now() - window.__loadActionStart, now: performance.now(),
            json: window.__loadJson.filter(entry => entry.start >= window.__loadActionStart).map(entry => ({ ...entry, start: entry.start - window.__loadActionStart, end: entry.end - window.__loadActionStart })),
            observations: window.__loadObservations.filter(entry => entry.start >= window.__loadActionStart).map(entry => ({ ...entry, start: entry.start - window.__loadActionStart })),
            ready: controller.listing.state.items.filter(row => row.canReview).every(row => !!app.cleanup.preparedSelection(row, controller.state.revision)),
            resources: performance.getEntriesByType('resource').filter(entry => entry.startTime >= window.__loadActionStart).map(entry => ({
              path: new URL(entry.name).pathname, start: entry.startTime - window.__loadActionStart,
              request: entry.requestStart - window.__loadActionStart, bodyEnd: entry.responseEnd - window.__loadActionStart, duration: entry.duration, initiator: entry.initiatorType,
              wait: entry.responseStart - entry.requestStart, transfer: entry.responseEnd - entry.responseStart,
              bytes: entry.encodedBodySize, decodedBytes: entry.decodedBodySize,
              serverTiming: entry.serverTiming.map(item => ({ name: item.name, ms: item.duration }))
            })) };
        }, { revision: body.revision, keys: body.items.map(item => item.key) });
        expect(painted.ready).toBe(true);
        const sample = { width, name, httpStatus: response.status(), json: painted.json, observations: painted.observations, view: new URL(response.url()).searchParams.get('view'), pageSize: body.pageSize, rows: body.items.length, total: body.totalCount,
          actionToUsablePaintMs: painted.ms, importPhaseAtRequestStart: await response.headerValue('x-test-import-phase'), requestStartUtc: await response.headerValue('x-test-request-start'), serverTiming: await response.headerValue('server-timing'), payloadBytes: (await response.body()).length,
          requests: requests.slice(requestStart), failed: failed.slice(failureStart), resources: painted.resources };
        samples.push(sample); fs.appendFileSync(output, JSON.stringify(sample) + '\n');
        console.log(JSON.stringify({ width, name, ms: Math.round(painted.ms), rows: body.items.length, payload: sample.payloadBytes, requests: sample.requests.length }));
        expect(sample.requests.filter(item => item.path.endsWith('/tv/discover/preview'))).toHaveLength(1);
        if (concurrentImport) expect(['canonical-write', 'projection', 'commit']).toContain(sample.importPhaseAtRequestStart);

      }
      const navigation = page.getByRole('link', { name: /Library cleanup/ });
      if (width < 900) await page.getByRole('button', { name: 'Toggle navigation', exact: true }).click();
      await beginImport(page);
      await measure('cold-navigation', navigation);
      if (focus === 'search') {
        await page.getByRole('checkbox', { name: 'Include never-played titles', exact: true }).check();
        await measure('include-never-policy', page.getByRole('button', { name: 'Refresh preview', exact: true }));
        const search = region.getByRole('searchbox', { name: 'Search cleanup titles', exact: true });
        const toggle = region.getByLabel('Show ineligible titles', { exact: true });
        for (const size of [24, 96]) {
          if (size === 96) await measure('search-page-96', region.getByLabel('Titles per page', { exact: true }), 'select', '96');
          for (let index = 0; index < repetitions; index++) {
            await measure('global-search-' + index, search, 'fill', 'Catalog 0000');
            await measure('search-on-' + index, toggle);
            await measure('search-off-' + index, toggle);
            await measure('clear-search-' + index, search, 'fill', '');
          }
        }
        expect(errors).toEqual([]);
        await page.close();
        continue;
      }
      const toggle = region.getByLabel('Show ineligible titles', { exact: true });
      for (const size of [24, 96]) {
        if (size === 96) await beginImport(page);
        if (size === 96) await measure('first-96', region.getByLabel('Titles per page', { exact: true }), 'select');
        for (let index = 0; index < repetitions; index++) {
          await measure('toggle-on-' + index, toggle);
          await measure('toggle-off-' + index, toggle);
        }
        await measure('later-page', region.getByRole('button', { name: 'Next', exact: true }));
        await measure('later-page-toggle-on', toggle);
        await measure('later-page-toggle-off', toggle);
      }
      const bulk = region.getByRole('checkbox', { name: 'Select whole titles on this page', exact: true });
      await bulk.scrollIntoViewIfNeeded();
      const bulkRequests = requests.length;
      await bulk.click();
      const chosen = await page.evaluate(() => [...document.querySelector('lensarr-app').cleanup.state.selected]);
      expect(chosen.length).toBeLessThanOrEqual(200);
      if (chosen.length) await bulk.click();
      else await expect(page.locator('.toast')).toContainText('No selection was changed');
      expect(await page.evaluate(() => [...document.querySelector('lensarr-app').cleanup.state.selected])).toEqual([]);
      expect(requests.slice(bulkRequests).filter(item => /discover|preview|scopes/.test(item.path))).toEqual([]);
      const view = region.getByRole('combobox', { name: 'Cleanup view', exact: true });
      for (const mode of ['seasons', 'episodes']) {
        await beginImport(page);
        await measure(mode + '-first', view, 'select', mode);
        for (const size of [24, 96]) {
          if (size === 96) await beginImport(page);
          await measure(mode + '-size-' + size, region.getByLabel((mode === 'seasons' ? 'Seasons' : 'Episodes') + ' per page', { exact: true }), 'select', String(size));
          for (let index = 0; index < Math.min(repetitions, 5); index++) {
            await measure(mode + '-on-' + index, toggle);
            await measure(mode + '-off-' + index, toggle);
          }
          await measure(mode + '-later-page', region.getByRole('button', { name: 'Next', exact: true }));
        }
        if (concurrentImport) {
          for (const state of ['on', 'off']) {
            await beginImport(page, 'projection');
            await measure(mode + '-projection-' + state, toggle);
            expect(samples.at(-1).importPhaseAtRequestStart).toBe('projection');
          }
        }
      }
      // Change routes through the actual mobile drawer and application navigation.
      await beginImport(page);
      for (let index = 0; index < 3; index++) {
        if (width < 900) await page.getByRole('button', { name: 'Toggle navigation', exact: true }).click();
        await page.getByRole('link', { name: 'Overview', exact: true }).click();
        await expect(page.getByRole('heading', { name: 'A clearer view of your library', exact: true })).toBeVisible();
        if (width < 900) await page.getByRole('button', { name: 'Toggle navigation', exact: true }).click();
        await measure('repeat-navigation-' + index, navigation);
      }
      await beginImport(page);
      await measure('scoped-grouped-view', view, 'select', 'grouped');
      await page.getByRole('checkbox', { name: 'Include never-played titles', exact: true }).check();
      await measure('include-never-policy', page.getByRole('button', { name: 'Refresh preview', exact: true }));
      await measure('scoped-search', region.getByRole('searchbox', { name: 'Search cleanup titles', exact: true }), 'fill', 'Catalog 0000');
      const parent = region.locator('[data-scope="title-show-0"]').first();
      await measure('scoped-seasons', parent.getByRole('button', { name: 'Expand seasons in Catalog 0000', exact: true }));
      const season = parent.locator('[data-scope="title-show-0~tv~0"]').first();
      await measure('scoped-episodes', season.getByRole('button', { name: 'Expand Specials', exact: true }));
      const selectable = region.locator('.tv-browser-row > input:not(:disabled)').first();
      await selectable.scrollIntoViewIfNeeded();
      const selectionRequests = requests.length;
      await selectable.check();
      await expect(selectable).toBeChecked();
      await selectable.uncheck();
      expect(requests.slice(selectionRequests).filter(item => /discover|preview|scopes/.test(item.path))).toEqual([]);
      expect(errors).toEqual([]);
      await page.close();
    }
    const values = samples.map(sample => sample.actionToUsablePaintMs).sort((a,b) => a-b);
    for (const key of [...new Set(samples.map(sample => `${sample.width}/${sample.view}/${sample.pageSize}/${sample.name.replace(/-\d+$/, '')}`))]) {
      const group = samples.filter(sample => `${sample.width}/${sample.view}/${sample.pageSize}/${sample.name.replace(/-\d+$/, '')}` === key).map(sample => sample.actionToUsablePaintMs).sort((a,b) => a-b);
      console.log(JSON.stringify({ group: key, ...summary(group, strict, true) }));
    }
    const result = { kind: 'summary', focus, browser: browser.version(), conditions: JSON.parse(process.env.LENSARR_LOAD_CONDITIONS || '{}'), ...summary(values, strict, true) };
    fs.appendFileSync(output, JSON.stringify(result) + '\n');
    console.log(JSON.stringify(result));
    for (const value of values) checkLatency(value, strict);
  } finally { await browser.close(); }
})().catch(error => { console.error(error); process.exitCode = 1; });
