const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');
const { chromium, expect } = require('../../src/DavidHome.Lensarr/Frontend/node_modules/@playwright/test');
(async () => {
  const browser = await chromium.launch({ executablePath: process.env.LENSARR_CHROME_PATH || '/usr/bin/google-chrome', headless: true, args: ['--no-sandbox'] });
  try {
    const page = await browser.newPage({ viewport: { width: 1440, height: 1100 }, reducedMotion: 'reduce' });
    const errors = []; page.on('pageerror', error => errors.push(error.message));
    await page.goto(process.env.LENSARR_TEST_URL);
    await page.getByLabel('Username', { exact: true }).fill('admin');
    await page.getByLabel('Password', { exact: true }).fill(process.env.LENSARR_TEST_PASSWORD);
    await page.getByRole('button', { name: 'Sign in', exact: true }).click();
    await expect(page.getByRole('heading', { name: 'A clearer view of your library', exact: true })).toBeVisible();
    await page.getByRole('link', { name: /Library cleanup/ }).click();
    await require('./tv-scopes.cjs')(page, fs.mkdtempSync(path.join(os.tmpdir(), 'lensarr-tv-browser-')));
    expect(errors).toEqual([]);
  } finally { await browser.close(); }
})().catch(error => { console.error(error); process.exitCode = 1; });
