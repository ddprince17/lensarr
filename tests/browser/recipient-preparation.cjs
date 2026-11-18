const { chromium, expect } = require('../../src/DavidHome.Lensarr/Frontend/node_modules/@playwright/test');

(async () => {
  let input = '';
  for await (const chunk of process.stdin) input += chunk;
  const data = JSON.parse(input);
  const browser = await chromium.launch({ executablePath: process.env.LENSARR_CHROME_PATH || '/usr/bin/google-chrome', headless: true, args: ['--no-sandbox'] });
  try {
    const context = await browser.newContext({ viewport: { width: data.width, height: 900 } });
    const page = await context.newPage();
    page.setDefaultTimeout(5000);
    await page.goto(data.origin);
    await page.getByLabel('Username', { exact: true }).fill('notice-admin');
    await page.getByLabel('Password', { exact: true }).fill('notice-test-password-123');
    await page.getByRole('button', { name: 'Sign in', exact: true }).click();
    if (data.width < 900) await page.getByRole('button', { name: 'Toggle navigation', exact: true }).click();
    const directoryRequests = [];
    page.on('response', response => {
      if (new URL(response.url()).pathname.endsWith('/recipient-status')) directoryRequests.push(response.status());
    });
    const navigationStart = Date.now();
    await page.getByRole('link', { name: 'Removal notices', exact: true }).click();
    await expect(page.getByRole('button', { name: /first/ })).toBeVisible();
    const initialMs = Date.now() - navigationStart;
    await expect(page.getByRole('heading', { name: 'Recipients', exact: true })).toBeVisible();
    await page.getByRole('button', { name: 'Send notices', exact: true }).click();
    const dialog = page.getByRole('dialog', { name: 'Review captured recipients', exact: true });
    await expect(dialog).toContainText('100 captured');
    await expect(dialog).toContainText('97 eligible');
    await expect(dialog).toContainText('1 held for review');
    await expect(dialog).toContainText('1 held for an eligibility issue');
    await expect(dialog).toContainText('1 excluded at send');
    await expect(dialog.locator('li')).toHaveCount(0);
    await expect(dialog.getByRole('searchbox')).toHaveCount(0);
    expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(true);
    await page.emulateMedia({ colorScheme: 'dark' });
    await page.screenshot({ path: `/tmp/own35-recipient-summary-${data.width}-dark.png` });
    await page.emulateMedia({ colorScheme: 'light' });
    await page.screenshot({ path: `/tmp/own35-recipient-summary-${data.width}-light.png` });
    await dialog.getByRole('button', { name: 'Review changes', exact: true }).click();
    await expect(page.getByLabel('Search recipients')).toBeFocused();
    const filterStart = Date.now();
    await page.getByLabel('Search recipients').fill('first');
    await expect(page.getByRole('button', { name: /first/ })).toContainText('Needs attention');
    await expect(page.getByRole('button', { name: /recipient-01/ })).toHaveCount(0);
    const filterMs = Date.now() - filterStart;
    await page.getByRole('button', { name: 'Send notices', exact: true }).click();
    await dialog.getByRole('button', { name: 'Send to 97 eligible', exact: true }).click();
    await expect(page.getByRole('status', { name: 'Notice preparation summary' })).toContainText('97 notices queued');
    await expect(page.getByRole('status', { name: 'Notice preparation summary' })).toContainText('1 held for review')
    await expect(page.getByRole('status', { name: 'Notice preparation summary' })).toContainText('1 held for an eligibility issue');
    await page.getByLabel('Search recipients').fill('recipient-99');
    await expect(page.getByRole('button', { name: /recipient-99/ })).toContainText('Preview unavailable');
    await expect(page.getByRole('button', { name: /recipient-99/ })).toContainText('Captured identity changed');
    await page.getByLabel('Search recipients').fill('first');
    await page.getByRole('button', { name: /first/ }).click();
    await page.getByRole('button', { name: 'Review recipient', exact: true }).click();
    await expect(page.getByText('No Send records that this recipient was not notified.', { exact: false })).toBeVisible();
    await page.getByRole('button', { name: 'Confirm No Send', exact: true }).click();
    await expect(page.getByRole('alert')).toContainText('Enter a reason');
    await page.getByLabel('Reason for No Send').fill('Recipient requested no email');
    await page.getByRole('button', { name: 'Confirm No Send', exact: true }).click();
    await expect(page.getByRole('button', { name: /first/ })).toContainText('Not notified');
    expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(true);
    console.log(JSON.stringify({ width: data.width, captured: 100, queued: 97, heldResolvedNotNotified: true, initialMs, filterMs, directoryRequests: directoryRequests.length, conditions: 'synthetic Release Kestrel, local browser; includes debounce; server and render not separated' }));
    await context.close();
  } finally { await browser.close(); }
})().catch(error => { console.error(String(error.stack || error).replace(/[A-Za-z0-9_-]{43}/g, '[private]')); process.exitCode = 1; });
