const { chromium, expect } = require('../../src/DavidHome.Lensarr/Frontend/node_modules/@playwright/test');
(async () => {
  const browser = await chromium.launch({ executablePath: process.env.LENSARR_CHROME_PATH || '/usr/bin/google-chrome', headless: true, args: ['--no-sandbox'] });
  try {
    const context = await browser.newContext({ viewport: { width: 1440, height: 1000 } });
    const page = await context.newPage();
    const peopleCount = Number(process.env.LENSARR_PEOPLE_COUNT || 5000); let target = Number('9'.repeat(String(peopleCount).length - 1));
    const origin = process.env.LENSARR_TEST_URL, errors = [], measurements = [], payloads = [], apiResponses = [], duplicateRequests = [];
    page.on('response', async response => {
      if (response.url().includes('/api/')) apiResponses.push({ path: new URL(response.url()).pathname, status: response.status() });
    });
    page.on('pageerror', error => errors.push(error.message));
    page.on('request', request => {
      if (new URL(request.url()).pathname.endsWith('/people/duplicates')) duplicateRequests.push(request.url());
      if (request.method() === 'PATCH' && request.url().endsWith('/people/bulk')) payloads.push(request.postDataJSON());
    });
    const sessionResponse = await context.request.get(origin + '/api/v1/auth/session');
    const session = await sessionResponse.json();
    const login = await context.request.post(origin + '/api/v1/auth/login', {
      headers: { 'X-CSRF-TOKEN': session.csrf },
      data: { username: 'bulk-browser', password: 'synthetic-history-password' },
    });
    expect(login.status(), await login.text()).toBe(200);
    const cards = page.locator('people-page person-card');
    const measure = async (name, action, ready) => {
      await page.evaluate(() => { window.__peopleMeasureStart = performance.now(); performance.clearResourceTimings(); });
      const started = Date.now();
      await action();
      try { await ready(); } catch (error) {
        console.error(JSON.stringify({ name, url: page.url(), body: await page.locator('body').innerText(), loaded: await page.evaluate(() => ({ scripts: [...document.scripts].map(script => script.src), load: document.querySelector('lensarr-app')?.people?.load.toString(), duplicates: document.querySelector('lensarr-app')?.people?.duplicates?.state })), apiResponses, errors }));
        throw error;
      }
      await page.evaluate(() => new Promise(resolve => requestAnimationFrame(() => requestAnimationFrame(resolve))));
      const metric = await page.evaluate(() => ({ ms: performance.now() - window.__peopleMeasureStart, requests: performance.getEntriesByType('resource').filter(r => r.name.includes('/api/')).map(r => ({ path: new URL(r.name).pathname, totalMs: r.duration, responseMs: r.responseEnd - r.responseStart, waitingMs: r.responseStart - r.requestStart, bytes: r.encodedBodySize, responseEnd: r.responseEnd })) }));
      // A full navigation resets performance.now(); use wall time through rendered results for that case.
      if (name.includes('navigation')) metric.ms = Date.now() - started;
      metric.renderTailMs = await page.evaluate(last => performance.now() - last, Math.max(0, ...metric.requests.map(r => r.responseEnd)));
      measurements.push({ name, ...metric });
      expect(metric.ms, JSON.stringify(measurements)).toBeLessThan(1000);
    };
    for (const name of ['cold navigation', 'repeat navigation']) {
      await measure(name, () => page.goto(origin + '/?bulk-browser=' + encodeURIComponent(name) + '#people'), () => expect(cards).toHaveCount(24));
      await page.evaluate(() => clearInterval(document.querySelector('lensarr-app').timer));
    }
    const filter = page.getByLabel('Filter people by activity', { exact: true });
    for (const value of ['active', 'all', 'active', 'all']) {
      const response = page.waitForResponse(r => r.url().includes('/people/browse?') && new URL(r.url()).searchParams.get('activity') === value);
      await measure('activity ' + value, () => filter.selectOption(value), async () => { await response; await expect(page.locator('people-page [aria-busy="true"]')).toHaveCount(0); await expect(cards).toHaveCount(24); });
    }
    const pageSelect = page.getByRole('checkbox', { name: 'Select people on this page', exact: true });
    const geometry = async () => page.evaluate(() => {
      const toolbar = document.querySelector('.person-selection-actions');
      const grid = document.querySelector('.people-results');
      const row = toolbar.getBoundingClientRect();
      const result = grid.getBoundingClientRect();
      const centers = [...toolbar.querySelectorAll('.person-selection-extra > *')].map(element => { const box = element.getBoundingClientRect(); return box.top + box.height / 2; });
      const label = toolbar.querySelector('.person-selection-control').getBoundingClientRect(); const count = toolbar.querySelector('.person-selection-count'); const style = getComputedStyle(count); return { height: row.height, gridOffset: result.top - row.top, scrollY: window.scrollY, centers, labelCenter: label.top + label.height / 2, fontSize: style.fontSize, lineHeight: style.lineHeight, numerals: style.fontVariantNumeric };
    });
    const stable = (before, after, label) => {
      expect(Math.abs(before.height - after.height), label + ' toolbar').toBeLessThanOrEqual(1);
      expect(Math.abs(before.gridOffset - after.gridOffset), label + ' grid').toBeLessThanOrEqual(1);
    };
    const baseline = await page.addStyleTag({ content: '.person-selection-extra { display: contents !important; } .person-selection-extra[inert] { display: none !important; } .person-selection-count { font-size: inherit !important; line-height: normal !important; } .person-selection-control { margin-bottom: 7px !important; }' });
    const oldEmpty = await geometry();
    await cards.first().getByRole('checkbox').check();
    const oldOne = await geometry();
    expect(Math.abs(oldOne.gridOffset - oldEmpty.gridOffset)).toBeGreaterThan(1);
    await page.getByRole('button', { name: 'Clear', exact: true }).click();
    await baseline.evaluate(element => element.remove());
    const layouts = [];
    for (const width of [1440, 320, 390]) {
      await page.setViewportSize({ width, height: 844 });
      await page.evaluate(() => window.scrollTo(0, 0));
      const empty = await geometry();
      const inaccessible = await page.locator('.person-selection-extra button').first().evaluate(button => { button.focus(); return document.activeElement !== button; });
      expect(inaccessible).toBe(true);
      const firstCheckbox = cards.first().getByRole('checkbox'); await firstCheckbox.focus(); await firstCheckbox.press('Space');
      await expect(firstCheckbox).toBeChecked(); await expect(firstCheckbox).toBeFocused();
      const one = await geometry(); stable(empty, one, `${width} first selection`);
      await pageSelect.check();
      await expect(page.locator('.person-selection-count')).toContainText('24 selected');
      const all = await geometry(); stable(empty, all, `${width} page selection`);
      expect(Math.max(...all.centers) - Math.min(...all.centers)).toBeLessThanOrEqual(1);
      if (width === 1440) expect(Math.abs(all.labelCenter - all.centers[0])).toBeLessThanOrEqual(1);
      expect(all.fontSize).toBe('13px'); expect(all.lineHeight).toBe('18.2px'); expect(all.numerals).toContain('tabular-nums');
      await page.getByRole('button', { name: 'Clear', exact: true }).click();
      const cleared = await geometry(); stable(empty, cleared, `${width} clear`);
      expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(true);
      layouts.push({ width, empty, one, all, cleared });
    }
    console.log(JSON.stringify({ baseline: { empty: oldEmpty, one: oldOne }, layouts }));
    await page.setViewportSize({ width: 1440, height: 1000 });
    await cards.first().getByRole('checkbox').check();
    await expect(page.getByRole('dialog')).toHaveCount(0);
    await pageSelect.check();
    await expect(page.getByText('24 selected', { exact: false })).toBeVisible();
    const nextResponse = page.waitForResponse(r => r.url().includes('/people/browse?') && new URL(r.url()).searchParams.has('cursor'));
    await measure('next page', () => page.getByRole('navigation', { name: 'People pages', exact: true }).getByRole('button', { name: 'Next', exact: true }).click(), async () => {
      await nextResponse;
      await expect(page.getByText('24 not on this page', { exact: false })).toBeVisible();
      await expect(cards).toHaveCount(24);
    });
    await cards.first().getByRole('checkbox').check();
    const selectedIds = await page.evaluate(() => [...document.querySelector('lensarr-app').people.selected.keys()]);
    expect(selectedIds).toHaveLength(25);
    target = await page.evaluate(({ ids, count }) => Array.from({ length: count - Math.ceil(count / 10) }, (_, index) => Math.ceil(count / 10) + index).find(index => !ids.includes('person-' + index)), { ids: selectedIds, count: peopleCount });
    expect(target).toBeDefined();
    const searchResponse = page.waitForResponse(r => r.url().includes('/people/browse?') && new URL(r.url()).searchParams.get('search') === 'Viewer ' + target);
    await measure('search', () => page.getByLabel('Search people', { exact: true }).fill('Viewer ' + target), async () => {
      await searchResponse; await expect(cards).toHaveCount(1);
    });
    await expect(page.getByText('25 not on this page', { exact: false })).toBeVisible();
    const edit = page.getByRole('button', { name: 'Edit selected', exact: true });
    expect(duplicateRequests, JSON.stringify(await page.evaluate(() => ({
      scripts: [...document.scripts].map(script => script.src),
      peopleLoad: document.querySelector('lensarr-app').people.load.toString(),
      duplicateState: document.querySelector('lensarr-app').people.duplicates.state,
    })))).toEqual([]);
    const duplicateSummary = page.locator('people-duplicates summary');
    await expect(duplicateSummary).toContainText('Open Review matches');
    let enter, release;
    let entered = new Promise(resolve => { enter = resolve; });
    let held = new Promise(resolve => { release = resolve; });
    await page.route('**/api/v1/people/duplicates?*', async route => {
      enter(); await held;
      await route.fulfill({ status: 503, json: { error: 'Synthetic duplicate check unavailable' } }).catch(() => {});
    });
    await duplicateSummary.click(); await entered;
    await expect(duplicateSummary).toContainText('Checking for duplicate profiles');
    const cancelled = page.waitForEvent('requestfailed', { predicate: request => request.url().includes('/people/duplicates?') });
    await duplicateSummary.click(); await cancelled; release();
    await expect(page.locator('people-duplicates details')).not.toHaveAttribute('open', '');
    await expect(page.locator('people-duplicates')).not.toContainText('No matching duplicate profiles.');
    entered = new Promise(resolve => { enter = resolve; });
    held = new Promise(resolve => { release = resolve; });
    await duplicateSummary.click(); await entered;
    await edit.click();
    const pendingDialog = page.getByRole('dialog');
    await pendingDialog.getByLabel('Library access', { exact: true }).selectOption('noLibraries');
    release();
    await expect(duplicateSummary).toContainText('Duplicate check unavailable');
    await expect(pendingDialog.getByLabel('Library access', { exact: true })).toHaveValue('noLibraries');
    await expect(pendingDialog).toContainText('25 selected:');
    await page.keyboard.press('Escape');
    await duplicateSummary.click();
    await page.unroute('**/api/v1/people/duplicates?*');
    await edit.click();
    const dialog = page.getByRole('dialog'), access = dialog.getByLabel('Library access', { exact: true }), notices = dialog.getByLabel('Include this person in removal notices', { exact: true }), apply = dialog.getByRole('button', { name: 'Apply changes', exact: true });
    await expect(access).toHaveValue(''); await expect(notices).toHaveValue(''); await expect(apply).toBeDisabled();
    await expect(dialog).toContainText('25 selected:');
    await page.keyboard.press('Escape'); await expect(edit).toBeFocused();
    await edit.click();
    await access.selectOption('useSyncedAccess');
    await apply.focus(); await page.keyboard.press('Tab'); await expect(dialog.getByRole('button', { name: 'Close dialog' })).toBeFocused();
    await page.keyboard.press('Shift+Tab'); await expect(apply).toBeFocused();
    await page.route('**/api/v1/people/bulk', route => route.fulfill({ status: 409, json: { error: 'Synthetic stale selection' } }));
    await apply.click();
    await expect(dialog.getByRole('alert')).toContainText('Synthetic stale selection');
    await expect(access).toHaveValue('useSyncedAccess'); await expect(dialog).toContainText('25 selected:');
    expect(payloads.at(-1).accessAction).toBe('useSyncedAccess'); expect(payloads.at(-1).reportEnabled).toBe(null);
    await page.unroute('**/api/v1/people/bulk');
    await notices.selectOption('false');
    await apply.click();
    await expect(dialog).toHaveCount(0); await expect(pageSelect).toBeFocused();
    await expect(edit).toHaveCount(0);
    await expect(page.getByText('25 changed, 0 unchanged.', { exact: true })).toBeVisible();
    expect(payloads.at(-1).ids).toHaveLength(25); expect(payloads.at(-1).reportEnabled).toBe(false);
    await page.screenshot({ path: '/tmp/own28-people-desktop.png', fullPage: true });
    await page.setViewportSize({ width: 390, height: 844 });
    await pageSelect.check(); await edit.click(); await notices.selectOption('false');
    await expect(access).toHaveValue('');
    expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(true);
    await page.screenshot({ path: '/tmp/own28-people-mobile.png', fullPage: true });
    await apply.click(); await expect(dialog).toHaveCount(0); await expect(pageSelect).toBeFocused();
    await expect(page.getByText('0 changed, 1 unchanged.', { exact: true })).toBeVisible();
    expect(payloads.at(-1)).toEqual({ ids: ['person-' + target], accessAction: null, reportEnabled: false });
    expect(errors).toEqual([]);
    console.log(JSON.stringify({ conditions: `Release Kestrel loopback, headless Chrome, ${peopleCount} people / ${peopleCount * 2} accounts / ${30000 + peopleCount * 2} history rows / ${peopleCount * 6} counters, no debugger`, measurements, selection: 'desktop/mobile page/search/hidden/error/success/focus passed', jsErrors: errors }));
  } finally { await browser.close(); }
})().catch(error => { console.error(error); process.exitCode = 1; });
