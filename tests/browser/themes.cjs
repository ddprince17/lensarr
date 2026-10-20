const path = require('node:path');
const { expect } = require('../../src/DavidHome.MediaLibrary.Reporting/Frontend/node_modules/@playwright/test');

module.exports = async function verifyThemes(browser, workspace, artifactPath) {
  const errors = [];
  const watch = page => page.on('pageerror', error => errors.push(error.message));
  const picker = page => page.getByRole('combobox', { name: 'Theme', exact: true });
  const appearance = async (page, preference, dark) => {
    await expect(picker(page)).toHaveValue(preference);
    await expect(page.locator('body')).toHaveCSS('background-color', dark ? 'rgb(23, 39, 35)' : 'rgb(245, 246, 243)');
  };
  const context = await browser.newContext({ colorScheme: 'dark' });
  try {
    const page = await context.newPage();
    watch(page);
    await page.goto(process.env.LIBRARY_TEST_URL);
    await appearance(page, 'system', true);
    await page.emulateMedia({ colorScheme: 'light' });
    await appearance(page, 'system', false);

    await picker(page).selectOption('light');
    await page.emulateMedia({ colorScheme: 'dark' });
    await appearance(page, 'light', false);
    await page.reload();
    await appearance(page, 'light', false);

    await picker(page).selectOption('dark');
    await page.emulateMedia({ colorScheme: 'light' });
    await appearance(page, 'dark', true);
    await page.reload();
    await appearance(page, 'dark', true);

    await picker(page).selectOption('system');
    await appearance(page, 'system', false);
    await page.emulateMedia({ colorScheme: 'dark' });
    await appearance(page, 'system', true);

    const other = await context.newPage();
    watch(other);
    await other.goto(process.env.LIBRARY_TEST_URL);
    await appearance(other, 'system', true);
    await picker(other).selectOption('light');
    await appearance(page, 'light', false);
    await other.evaluate(() => localStorage.clear());
    await appearance(page, 'system', true);
    await other.close();

    await page.evaluate(() => localStorage.setItem('lens-theme', 'invalid-preference'));
    await page.reload();
    await appearance(page, 'system', true);
  } finally {
    await context.close();
  }

  for (const failure of ['SecurityError', 'QuotaExceededError']) {
    const limited = await browser.newContext({ colorScheme: 'dark' });
    try {
      await limited.addInitScript(errorName => {
        const fail = () => { throw new DOMException('Storage unavailable for this test', errorName); };
        if (errorName === 'SecurityError') Object.defineProperty(window, 'localStorage', { get: fail });
        else Storage.prototype.setItem = fail;
      }, failure);
      const page = await limited.newPage();
      watch(page);
      await page.goto(process.env.LIBRARY_TEST_URL);
      await appearance(page, 'system', true);
      await picker(page).selectOption('light');
      await appearance(page, 'light', false);
      await picker(page).selectOption('system');
      await appearance(page, 'system', true);
    } finally {
      await limited.close();
    }
  }

  await workspace.emulateMedia({ colorScheme: 'dark' });
  await appearance(workspace, 'system', true);
  await picker(workspace).selectOption('light');
  await appearance(workspace, 'light', false);
  await picker(workspace).selectOption('dark');
  await appearance(workspace, 'dark', true);
  await workspace.screenshot({ path: path.join(artifactPath, 'overview-dark-desktop.png'), fullPage: true });
  for (const width of [390, 320]) {
    await workspace.setViewportSize({ width, height: 844 });
    await expect(picker(workspace)).toBeVisible();
    expect(await workspace.evaluate(() => document.body.scrollWidth)).toBeLessThanOrEqual(width);
  }
  await workspace.setViewportSize({ width: 390, height: 844 });
  await workspace.screenshot({ path: path.join(artifactPath, 'overview-dark-mobile.png'), fullPage: true });
  await picker(workspace).selectOption('system');
  await workspace.emulateMedia({ colorScheme: 'light' });
  await appearance(workspace, 'system', false);
  await workspace.setViewportSize({ width: 1440, height: 1100 });
  expect(errors).toEqual([]);
  console.log('System, light/dark overrides, persistence, cross-tab changes and unavailable storage passed.');
};
