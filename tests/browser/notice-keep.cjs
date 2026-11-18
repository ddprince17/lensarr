const { chromium, expect } = require('../../src/DavidHome.Lensarr/Frontend/node_modules/@playwright/test');

(async () => {
  let input = '';
  for await (const chunk of process.stdin) input += chunk;
  const data = JSON.parse(input);
  const browser = await chromium.launch({ executablePath: process.env.LENSARR_CHROME_PATH || '/usr/bin/google-chrome', headless: true, args: ['--no-sandbox'] });
  try {
    const context = await browser.newContext({ viewport: { width: data.width, height: 900 } });
    const page = await context.newPage();
    const errors = [];
    const writes = [];
    const requestMetadata = [];
    const reads = [];
    page.on('request', request => {
      if (new URL(request.url()).pathname.endsWith('/notice/items')) reads.push(new URL(request.url()).pathname);
    });
    page.on('pageerror', error => errors.push(error.name));
    page.on('request', request => {
      requestMetadata.push({ path: new URL(request.url()).pathname, type: request.resourceType(), method: request.method() });
      if (request.method() === 'POST') writes.push(new URL(request.url()).pathname);
    });
    await page.setContent(data.html);
    const cta = page.getByRole('link', { name: 'View your notice and request to keep an item', exact: true });
    await expect(cta).toHaveCount(1);
    const link = await cta.getAttribute('href');
    const parsed = new URL(link);
    expect(parsed.origin === data.origin).toBe(true);
    expect(parsed.pathname).toBe('/notice/');
    expect(parsed.search).toBe('');
    const pair = parsed.hash.slice(1).split('.');
    expect(pair.length).toBe(2);
    expect(pair.every(value => /^[A-Za-z0-9_-]{43}$/.test(value))).toBe(true);
    const textLink = data.text.match(/View your notice and request to keep an item: (https?:\/\/\S+)/)?.[1];
    expect(textLink === link).toBe(true);
    expect((await page.getByRole('link', { name: /Sign in to request/ }).count())).toBe(0);
    if (data.items > 10) {
      const sectionLinks = await page.locator('a[href*="filter="]').evaluateAll(links => links.map(link => link.href));
      expect(sectionLinks.length).toBe(2);
      expect(sectionLinks.every(value => new URL(value).hash === parsed.hash)).toBe(true);
    }
    const started = Date.now();
    const initialResponse = page.waitForResponse(response => new URL(response.url()).pathname.endsWith('/notice/items') && response.status() === 200);
    await cta.click();
    const requestButtons = page.getByRole('button', { name: 'Request to keep', exact: true });
    await expect(requestButtons.first()).toBeVisible();
    await page.evaluate(() => new Promise(resolve => requestAnimationFrame(() => requestAnimationFrame(resolve))));
    const initialMs = Date.now() - started;
    expect(initialMs).toBeLessThan(1000);
    const initialRequests = requestMetadata.slice();
    const initialRenderTailMs = await page.evaluate(() => {
      const read = performance.getEntriesByType('resource').filter(entry => new URL(entry.name).pathname.endsWith('/notice/items')).at(-1);
      return read ? performance.now() - read.responseEnd : null;
    });
    const initialReply = await initialResponse;
    const initialPayloadBytes = (await initialReply.body()).length;
    const serverTiming = initialReply.headers()['server-timing'];
    expect(reads).toHaveLength(1);
    const filterReadStart = reads.length;
    const filterStarted = Date.now();
    await page.getByLabel('Show planned items', { exact: true }).selectOption('other');
    await expect(page.locator('#notice-status')).toContainText('Showing');
    await expect(page.locator('#notice-items tr').first()).toContainText('Other planned item');
    await page.evaluate(() => new Promise(resolve => requestAnimationFrame(() => requestAnimationFrame(resolve))));
    const filterMs = Date.now() - filterStarted;
    expect(filterMs).toBeLessThan(1000);
    expect(reads.length - filterReadStart).toBe(1);
    expect(await context.cookies()).toHaveLength(0);
    expect(await page.evaluate(() => location.hash)).toBe('');
    expect(await page.evaluate(proof => JSON.stringify(sessionStorage).includes(proof) && !JSON.stringify(localStorage).includes(proof), pair[1])).toBe(true);
    expect(writes).toHaveLength(0);
    await requestButtons.first().click();
    const dialog = page.getByRole('dialog', { name: 'Request to keep this item', exact: true });
    await expect(dialog).toBeVisible();
    const reason = dialog.getByLabel('Why would you like to keep it?', { exact: true });
    await expect(reason).toBeFocused();
    await page.keyboard.press('Shift+Tab');
    await expect(dialog.getByRole('button', { name: 'Send keep request', exact: true })).toBeFocused();
    await page.keyboard.press('Escape');
    await expect(dialog).not.toBeVisible();
    await expect(requestButtons.first()).toBeFocused();
    expect(writes).toHaveLength(0);
    const reloadStarted = Date.now();
    await page.reload();
    await expect(page.locator('#notice-items tr')).toHaveCount(Math.min(data.items, 10));
    const readReloadMs = Date.now() - reloadStarted;
    expect(readReloadMs).toBeLessThan(1000);
    await expect(requestButtons.first()).toBeVisible();
    await expect(page.locator('#notice-keep-help')).toContainText('Choose an item');
    const reopenStarted = Date.now();
    await page.goto(link);
    await expect(requestButtons.first()).toBeVisible();
    const reopenMs = Date.now() - reopenStarted;
    expect(reopenMs).toBeLessThan(1000);
    expect(await page.evaluate(proof => JSON.stringify(sessionStorage).includes(proof), pair[1])).toBe(true);
    await requestButtons.first().click();
    await reason.fill('Please retain this exact item <script>literal text</script>');
    expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(true);
    await page.screenshot({ path: `/tmp/own28-keep-dialog-${data.width}.png` });
    await page.route('**/notice/keep-requests', route => route.fulfill({ status: 503, contentType: 'application/json', body: JSON.stringify({ error: 'Temporarily unavailable. Try again.' }) }));
    await dialog.getByRole('button', { name: 'Send keep request', exact: true }).click();
    await expect(dialog.getByRole('alert')).toContainText('Temporarily unavailable');
    await expect(reason).toHaveValue('Please retain this exact item <script>literal text</script>');
    await page.unroute('**/notice/keep-requests');
    await dialog.getByRole('button', { name: 'Send keep request', exact: true }).click();
    await expect(dialog).not.toBeVisible();
    await expect(page.locator('#notice-keep-feedback')).toContainText('pending administrator review');
    await expect(page.getByText('Your keep request is pending administrator review.', { exact: true })).toBeVisible();
    await page.reload();
    await expect(page.getByText('Your keep request is pending administrator review.', { exact: true })).toBeVisible();
    await expect(requestButtons.first()).toBeVisible();
    await expect(page.locator('#notice-selection')).toBeVisible();
    await requestButtons.first().click();
    await expect(dialog).toBeVisible();
    await page.keyboard.press('Escape');
    await page.locator('#notice-select-page').check();
    await page.locator('#notice-review-selection').click();
    await expect(page.locator('#notice-bulk-dialog')).toBeVisible();
    await page.keyboard.press('Escape');
    await page.route('**/notice/items?**', route => route.fulfill({ status: 503 }));
    await page.reload();
    await expect(page.locator('#notice-status')).toContainText('temporarily unavailable');
    await page.unroute('**/notice/items?**');
    await page.reload();
    await expect(page.getByText('Your keep request is pending administrator review.', { exact: true })).toBeVisible();
    await expect(requestButtons.first()).toBeVisible();
    expect(writes).toHaveLength(2);
    expect(errors).toHaveLength(0);

    // An explicit read-only link must not recover a previously paired proof.
    await page.goto(`${parsed.origin}${parsed.pathname}#${pair[0]}`);
    await expect(page.locator('#notice-items tr')).toHaveCount(Math.min(data.items, 10));
    await expect(requestButtons).toHaveCount(0);
    await page.reload();
    await expect(requestButtons).toHaveCount(0);
    expect(await page.evaluate(proof => !JSON.stringify(sessionStorage).includes(proof), pair[1])).toBe(true);
    await page.goto(link);
    await expect(requestButtons.first()).toBeVisible();
    await page.goto(`${parsed.origin}${parsed.pathname}#${pair[0]}.${'A'.repeat(43)}`);
    await expect(page.locator('#notice-keep-help')).toContainText('does not have its separate request proof');
    expect(await page.evaluate(() => Object.keys(sessionStorage).every(key => !key.includes('.keep:')))).toBe(true);
    await page.reload();
    await expect(requestButtons).toHaveCount(0);
    await page.goto(link);
    await expect(requestButtons.first()).toBeVisible();
    // Storage denial keeps the actual email pair usable in memory, without persistence.
    const blocked = await browser.newContext({ viewport: { width: data.width, height: 900 } });
    await blocked.addInitScript(() => {
      for (const method of ['getItem', 'setItem', 'removeItem']) {
        Storage.prototype[method] = () => { throw new DOMException('Storage unavailable', 'SecurityError'); };
      }
    });
    const blockedPage = await blocked.newPage();
    await blockedPage.goto(link);
    await expect(blockedPage.getByRole('button', { name: 'Request to keep', exact: true }).first()).toBeVisible();
    await blockedPage.reload();
    await expect(blockedPage.locator('#notice-status')).toContainText('invalid or has expired');
    await blocked.close();

    const adminContext = await browser.newContext({ viewport: { width: 1440, height: 1000 } });
    const session = await (await adminContext.request.get(`${data.origin}/api/v1/auth/session`)).json();
    const login = await adminContext.request.post(`${data.origin}/api/v1/auth/login`, {
      headers: { 'X-CSRF-TOKEN': session.csrf },
      data: { username: 'notice-admin', password: 'notice-test-password-123' },
    });
    expect(login.status()).toBe(200);
    const admin = await adminContext.newPage();
    await admin.goto(`${data.origin}/#reports`);
    const requests = admin.getByRole('table', { name: 'Keep requests', exact: true });
    await expect(requests).toContainText('Please retain this exact item <script>literal text</script>');
    await expect(requests).toContainText('Pending');
    await expect(requests.getByRole('button', { name: 'Keep title', exact: true })).toBeVisible();
    expect(await admin.locator('script').filter({ hasText: 'literal text' }).count()).toBe(0);
    console.log(JSON.stringify({ items: data.items, width: data.width, initialMs, filterMs, readReloadMs, reopenMs, initialDataRequests: 1, filterDataRequests: 1, initialPayloadBytes, serverTiming, initialRequests, initialRenderTailMs, publicPostAttempts: writes.length,
      canonicalPendingRequestsExpected: 1, adminQueueVisible: true, noIdentityCookiesForRecipient: true, writeProofTabScoped: true,
      conditions: 'small synthetic Release Kestrel, actual Razor HTML/text through fake SMTP, anonymous recipient then normal admin login; no provider or external SMTP calls' }));
  } finally {
    await browser.close();
  }
})().catch(error => {
  console.error(String(error.stack || error).replace(/[A-Za-z0-9_-]{43}/g, '[notice proof]'));
  process.exitCode = 1;
});
