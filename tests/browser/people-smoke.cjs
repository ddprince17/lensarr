const fs = require('fs');
const path = require('path');
const { chromium, expect } = require('../../src/DavidHome.Lensarr/Frontend/node_modules/@playwright/test');

(async () => {
  const browser = await chromium.launch({ executablePath: process.env.LENSARR_CHROME_PATH || '/usr/bin/google-chrome', headless: true, args: ['--no-sandbox'] });
  try {
    const page = await browser.newPage({ viewport: { width: 1440, height: 1000 } });
    const errors = []; page.on('pageerror', error => errors.push(error.message));
    await page.goto(process.env.LENSARR_TEST_URL);
    await page.getByLabel('Username', { exact: true }).fill('admin');
    await page.getByLabel('Password', { exact: true }).fill(process.env.LENSARR_TEST_PASSWORD);
    await page.getByRole('button', { name: 'Sign in', exact: true }).click();
    await expect(page.getByRole('heading', { name: 'A clearer view of your library' })).toBeVisible();
    const artifacts = path.resolve('artifacts/browser'); fs.mkdirSync(artifacts, { recursive: true });
    await require('./reports-recipient-ui.cjs')(page);
    await require('./people.cjs')(page, artifacts);
    await require('./people-duplicates.cjs')(page, artifacts);
    await require('./watch-time-sources.cjs')(page, artifacts);
    await page.getByRole('link', { name: 'People', exact: true }).click();
    await page.locator('.person-card').first().getByRole('button', { name: 'View activity', exact: true }).click();
    await page.getByRole('button', { name: 'Sources & calculations', exact: true }).click();
    await expect(page.getByRole('dialog').locator('.watch-source').first()).toBeVisible();
    await page.getByRole('button', { name: 'Close dialog', exact: true }).click();
    await require('./person-accounts.cjs')(page, artifacts);
    await require('./watch-time-estimates.cjs')(page, artifacts);
    await require('./jellyfin-watch-time-estimates.cjs')(page, artifacts);
    await require('./plex-statistics.cjs')(page, artifacts);
    await require('./artwork.cjs')(page, artifacts);
    expect(errors).toEqual([]);
    console.log('People browsing, details, cancellation, mobile presentation, existing duration and artwork workflows passed.');
  } finally { await browser.close(); }
})().catch(error => { console.error(error.name + ': ' + error.message); process.exitCode = 1; });
