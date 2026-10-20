const path = require('node:path');
const fs = require('node:fs');
const { chromium, expect } = require('../../src/DavidHome.MediaLibrary.Reporting/Frontend/node_modules/@playwright/test');

(async () => {
  const browser = await chromium.launch({
    executablePath: process.env.LIBRARY_CHROME_PATH || '/usr/bin/google-chrome',
    headless: true,
    args: ['--no-sandbox'],
  });
  try {
    const context = await browser.newContext({ viewport: { width: 1440, height: 1100 } });
    const page = await context.newPage();
    const errors = [];
    page.on('pageerror', error => errors.push(error.message));
    await page.goto(process.env.LIBRARY_TEST_URL);
    await expect(page.getByRole('heading', { name: 'Create your workspace', exact: true })).toBeVisible();
    await expect(page.locator('input[name="token"]')).toHaveCount(0);
    const artifactPath = path.resolve('artifacts/browser');
    fs.mkdirSync(artifactPath, { recursive: true });
    await page.screenshot({ path: path.join(artifactPath, 'first-run-setup.png'), fullPage: true });
    await page.getByLabel('Username', { exact: true }).fill('admin');
    await page.getByLabel('Password', { exact: true }).fill(process.env.LIBRARY_TEST_PASSWORD);
    await page.getByRole('button', { name: 'Create workspace', exact: true }).click();
    await expect(page.getByRole('heading', { name: 'A clearer view of your library' })).toBeVisible();

    const response = await context.request.get(new URL('/api/v1/auth/session', process.env.LIBRARY_TEST_URL).href);
    expect(response.ok()).toBe(true);
    const session = await response.json();
    expect(session.authenticated).toBe(true);
    expect(session.setupRequired).toBe(false);
    expect(session.role).toBe('admin');
    expect(errors).toEqual([]);
    console.log('First-run administrator creation and automatic sign-in passed.');
  } finally {
    await browser.close();
  }
})().catch(error => { console.error(error); process.exit(1); });
