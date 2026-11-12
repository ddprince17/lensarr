const path = require('path');
const { expect } = require('../../src/DavidHome.Lensarr/Frontend/node_modules/@playwright/test');

module.exports = async function verifyMediaLoading(page, artifactPath) {
  const pattern = '**/api/v1/tv/*/scopes/*/viewers*';
  const pending = [];
  let calls = 0;
  const handler = async route => {
    const attempt = ++calls;
    if (attempt <= 2) {
      let release;
      const gate = new Promise(resolve => { release = resolve; });
      let finished;
      const done = new Promise(resolve => { finished = resolve; });
      pending.push({ release, done });
      await gate;
      try {
        await route.fulfill({ json: { items: attempt === 1 ? [{ id: 'old', name: 'Outdated viewer', plays: 999, nativeHistoryPlays: 0, providerPlayCount: null, watchHours: 999, lastPlayedAt: null }] : [], hasMore: false, nextCursor: null, pageSize: 24 } });
      } catch (error) {
        if (!route.request().failure()) throw error;
      } finally {
        finished();
      }
    } else if (attempt === 3) {
      await route.fulfill({ status: 502, json: { error: 'Viewer activity is temporarily unavailable.' } });
    } else {
      await route.fulfill({ json: { items: [], hasMore: false, nextCursor: null, pageSize: 24 } });
    }
  };
  const title = page.getByRole('button', { name: 'View details for Arrival', exact: true });
  const dialog = page.getByRole('dialog');
  const activity = dialog.getByRole('region', { name: 'Viewer activity', exact: true });
  const empty = activity.getByText('No linked viewer activity in this reporting period.', { exact: true });
  await page.route(pattern, handler);
  try {
    await title.click();
    await dialog.locator('[data-evidence="viewers"] > summary').click();
    await expect.poll(() => calls).toBe(1);
    await expect(activity).toHaveAttribute('aria-busy', 'true');
    await expect(activity.getByText('Loading viewer activity…', { exact: true })).toBeVisible();
    await expect(empty).not.toBeVisible();
    await expect(dialog.getByRole('button', { name: 'Close dialog', exact: true })).toBeEnabled();
    await page.screenshot({ path: path.join(artifactPath, 'media-viewers-loading.png'), fullPage: true });
    const aborted = page.waitForEvent('requestfailed', { predicate: request => request.url().includes('/viewers'), timeout: 5000 });
    await dialog.getByRole('button', { name: 'Close dialog', exact: true }).click();
    await expect(dialog).not.toBeVisible();
    expect((await aborted).failure().errorText).toContain('ERR_ABORTED');
    await expect(title).toBeFocused();

    await title.click();
    await dialog.locator('[data-evidence="viewers"] > summary').click();
    await expect.poll(() => calls).toBe(2);
    await expect(empty).not.toBeVisible();
    pending[1].release();
    await pending[1].done;
    await expect(activity).toHaveAttribute('aria-busy', 'false');
    await expect(empty).toBeVisible();
    pending[0].release();
    await pending[0].done;
    await expect(dialog.getByText('Outdated viewer', { exact: true })).not.toBeVisible();
    await page.keyboard.press('Escape');
    await expect(dialog).not.toBeVisible();

    await title.click();
    await dialog.locator('[data-evidence="viewers"] > summary').click();
    await expect(activity.getByRole('alert')).toContainText('Viewer activity is temporarily unavailable.');
    await expect(empty).not.toBeVisible();
    await activity.getByRole('button', { name: 'Retry', exact: true }).click();
    await expect(empty).toBeVisible();
    await expect(activity.getByRole('alert')).not.toBeVisible();
    await dialog.getByRole('button', { name: 'Close dialog', exact: true }).click();
    await expect(dialog).not.toBeVisible();
  } finally {
    for (const request of pending) request.release();
    await Promise.all(pending.map(request => request.done));
    await page.unroute(pattern, handler);
  }
};
