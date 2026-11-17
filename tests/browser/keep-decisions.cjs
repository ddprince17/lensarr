const { chromium, expect } = require('../../src/DavidHome.Lensarr/Frontend/node_modules/@playwright/test');

(async () => {
  let input = '';
  for await (const chunk of process.stdin) input += chunk;
  const data = JSON.parse(input);
  const browser = await chromium.launch({ executablePath: process.env.LENSARR_CHROME_PATH || '/usr/bin/google-chrome', headless: true, args: ['--no-sandbox'] });
  try {
    const context = await browser.newContext({ viewport: { width: data.width, height: 1000 } });
    const session = await (await context.request.get(`${data.origin}/api/v1/auth/session`)).json();
    expect((await context.request.post(`${data.origin}/api/v1/auth/login`, { headers: { 'X-CSRF-TOKEN': session.csrf }, data: { username: 'notice-admin', password: 'notice-test-password-123' } })).status()).toBe(200);
    const page = await context.newPage();
    const errors = [];
    page.on('pageerror', error => errors.push(error.name));
    let documents = 0;
    let keepReads = 0;
    let writes = 0;
    page.on('request', request => {
      if (request.resourceType() === 'document') documents++;
      if (new URL(request.url()).pathname.endsWith('/keep-requests') && request.method() === 'GET') keepReads++;
    });
    const started = Date.now();
    await page.goto(`${data.origin}/#reports`);
    const row = page.locator(`[data-keep-request="${data.keepId}"]`);
    await expect(row).toContainText('Please retain');
    await page.evaluate(() => new Promise(resolve => requestAnimationFrame(() => requestAnimationFrame(resolve))));
    const initialMs = Date.now() - started;
    expect(initialMs).toBeLessThan(1000);
    const initialKeepReads = keepReads;
    const legacy = page.locator(`[data-keep-request="${data.legacyId}"]`);
    await expect(legacy).toContainText('no structured preservation-rule ownership record');
    await expect(legacy.getByRole('button', { name: 'Change answer' })).toHaveCount(0);
    await expect(legacy.getByRole('link')).toHaveAttribute('href', '#exceptions');
    const searchStarted = Date.now();
    const filtered = page.waitForResponse(response => new URL(response.url()).pathname.endsWith('/keep-requests') && response.request().method() === 'GET' && response.status() === 200);
    await page.getByRole('searchbox', { name: 'Search keep requests', exact: true }).fill('first');
    const filteredResponse = await filtered;
    await expect(row).toContainText('Please retain');
    await expect(legacy).toContainText('no structured preservation-rule ownership record');
    await page.evaluate(() => new Promise(resolve => requestAnimationFrame(() => requestAnimationFrame(resolve))));
    const filterMs = Date.now() - searchStarted;
    const filterPayloadBytes = (await filteredResponse.body()).length;
    expect(filterMs).toBeLessThan(1000);
    expect(keepReads).toBe(initialKeepReads + 1);
    let release;
    const blocked = new Promise(resolve => { release = resolve; });
    let conflict = false;
    await page.route('**/keep-requests/*/decision', async route => {
      writes++;
      if (writes === 1) await blocked;
      if (conflict) {
        conflict = false;
        await route.fulfill({ status: 409, contentType: 'application/json', body: JSON.stringify({ error: 'This request changed. Refresh before deciding again.' }) });
      } else await route.continue();
    });
    await row.getByRole('button', { name: 'Keep title', exact: true }).click();
    await expect(row.getByRole('status')).toHaveText('Saving answer…');
    await expect(row.getByRole('button', { name: 'Keep title', exact: true })).toBeDisabled();
    await expect(row.getByRole('button', { name: 'Decline', exact: true })).toBeDisabled();
    expect(writes).toBe(1);
    release();
    await expect(row.getByRole('status')).toContainText('Saved. This exact scope is preserved.');
    await row.getByRole('button', { name: 'Change answer' }).click();
    const form = row.getByRole('form');
    await expect(form.getByLabel('New answer', { exact: true })).toBeFocused();
    await form.getByLabel('New answer', { exact: true }).selectOption('declined');
    const reason = form.getByLabel('Reason for changing this answer', { exact: true });
    await reason.fill('Correct this answer while preserving manual rules');
    conflict = true;
    await form.getByRole('button', { name: 'Save answer' }).click();
    await expect(row.getByRole('alert')).toContainText('Refresh before deciding again');
    await expect(reason).toHaveValue('Correct this answer while preserving manual rules');
    await form.getByRole('button', { name: 'Save answer' }).click();
    await expect(form).toHaveCount(0);
    await expect(row.getByRole('status')).toContainText('Keep request declined');
    expect(keepReads).toBe(initialKeepReads + 1);
    expect(documents).toBe(1);
    expect(errors).toHaveLength(0);
    expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(true);
    await expect(page.getByRole('searchbox', { name: 'Search keep requests', exact: true })).toHaveValue('first');
    console.log(JSON.stringify({ width: data.width, initialMs, filterMs, initialKeepReads, filterDataRequests: 1, filterPayloadBytes, decisionPosts: writes, documentLoads: documents, targetedCommittedRow: true, conditions: 'small synthetic Release Kestrel, normal admin login, no SMTP/provider calls; server and serialization timings not separately measured' }));
  } finally {
    await browser.close();
  }
})().catch(error => { console.error(error.stack || String(error)); process.exitCode = 1; });
