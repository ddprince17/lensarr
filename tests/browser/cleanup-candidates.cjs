const path = require('path');
const { expect } = require('../../src/DavidHome.MediaLibrary.Reporting/Frontend/node_modules/@playwright/test');

module.exports = async function verifyCleanupCandidates(page, artifactPath) {
  const routePattern = '**/api/v1/cleanup/preview';
  const viewport = page.viewportSize();
  const approximate = { hours: 3, knownHours: 1, estimatedHours: 2, estimatedPlays: 2,
    missingDurationPlays: 1, source: 'Measured sessions and runtime estimates' };
  let previewRequests = 0;
  const preview = async route => {
    previewRequests++;
    const response = await route.fetch();
    const original = await response.json();
    expect(original.length).toBeGreaterThan(0);
    const base = original[0].item;
    const eligible = Array.from({ length: 230 }, (_, index) => {
      const watchTime = index === 1
        ? { hours: 3, knownHours: 3, estimatedHours: null, estimatedPlays: 0,
          missingDurationPlays: 0, source: 'Measured sessions' }
        : index === 2
          ? { hours: null, knownHours: null, estimatedHours: null, estimatedPlays: 0,
            missingDurationPlays: 1, source: 'Duration unavailable' }
          : approximate;
      return { item: { ...base, key: `cleanup-eligible-${index + 1}`,
        title: `Quiet title ${String(index + 1).padStart(3, '0')}`, year: index === 0 ? 1999 : 2020,
        watchHours: watchTime.hours, watchTime, historyReliable: false }, eligible: true, reasons: [],
        warnings: ['History coverage is unconfirmed for Plex; eligibility uses imported playback history'] };
    });
    const blocked = Array.from({ length: 72 }, (_, index) => ({
      item: { ...base, key: `cleanup-blocked-${index + 1}`,
        title: `Preserved title ${String(index + 1).padStart(3, '0')}`,
        watchHours: approximate.hours, watchTime: approximate }, eligible: false,
      reasons: ['Preservation rule: Family animation'],
      warnings: [],
    }));
    await route.fulfill({ response, json: [...eligible, ...blocked] });
  };
  await page.route(routePattern, preview);
  try {
    await page.reload();
    const review = page.getByRole('region', { name: 'Cleanup candidates', exact: true });
    const rows = review.locator('tbody tr');
    const search = review.getByRole('searchbox', { name: 'Search cleanup titles', exact: true });
    const blocked = review.getByRole('checkbox', { name: 'Show ineligible titles', exact: true });
    const selectPage = review.getByRole('checkbox', { name: 'Select eligible titles on this page', exact: true });
    const pagination = review.getByRole('navigation', { name: 'Cleanup pagination', exact: true });
    const next = pagination.getByRole('button', { name: 'Next', exact: true });
    const previous = pagination.getByRole('button', { name: 'Previous', exact: true });
    const pageSize = review.getByLabel('Cleanup titles per page', { exact: true });
    const selection = review.locator('.cleanup-selection-summary');
    const range = review.getByRole('status');

    await expect(rows).toHaveCount(25);
    await expect(range).toHaveText('1–25 of 230 titles');
    await expect(previous).toBeDisabled();
    await expect(rows.first().locator('td').nth(4)).toContainText('≈ 3');
    await expect(rows.first().locator('.watch-time-estimate')).toContainText('1 known hrs + 2 estimated hrs');
    await expect(rows.first().locator('.watch-time-estimate')).toContainText('Full viewing assumed');
    await expect(rows.first().locator('.candidate-warning')).toContainText('eligibility uses imported playback history');
    await expect(review.getByRole('checkbox', { name: 'Select Quiet title 001', exact: true })).toBeEnabled();
    await expect(rows.nth(1).locator('td').nth(4)).toHaveText('3');
    await expect(rows.nth(2).locator('td').nth(4)).toHaveText('—');

    await review.getByRole('checkbox', { name: 'Select Quiet title 001', exact: true }).check();
    await next.click();
    await expect(range).toHaveText('26–50 of 230 titles');
    await expect(selection).toContainText('1 selected outside this page');
    await selectPage.check();
    await expect(selection).toContainText('26 of 200 selected');
    await previous.click();
    expect(await selectPage.evaluate(element => element.indeterminate)).toBe(true);
    await selectPage.check();
    await expect(selection).toContainText('50 of 200 selected');
    await selectPage.uncheck();
    await expect(selection).toContainText('25 of 200 selected');
    await search.fill('  QUIET TITLE 050  ');
    await expect(rows).toHaveCount(1);
    await expect(review.getByRole('checkbox', { name: 'Select Quiet title 050', exact: true })).toBeChecked();
    await expect(selection).toContainText('24 selected outside this page');
    await search.fill('does not match any title');
    await expect(review.getByText('No matching titles', { exact: true })).toBeVisible();
    await expect(previous).toBeDisabled();
    await expect(next).toBeDisabled();
    await expect(selection).toContainText('25 of 200 selected');
    await search.fill('1999');
    await expect(rows).toHaveCount(1);
    await expect(rows.first()).toContainText('Quiet title 001');
    await search.fill('history coverage is unconfirmed');
    await expect(range).toHaveText('1–25 of 230 titles');

    await search.clear();
    await blocked.check();
    await expect(range).toHaveText('1–25 of 302 titles');
    await next.click();
    await pageSize.selectOption('100');
    await expect(range).toHaveText('1–100 of 302 titles');
    await expect(rows).toHaveCount(100);
    await search.fill('family ANIMATION');
    await expect(rows).toHaveCount(72);
    await expect(range).toHaveText('1–72 of 72 titles');
    await expect(selectPage).toBeDisabled();
    await expect(review.getByRole('checkbox', { name: 'Select Preserved title 001', exact: true })).toBeDisabled();
    await expect(rows.first().locator('td').nth(4)).toContainText('≈ 3');
    await search.fill('Preserved title 072');
    await expect(rows).toHaveCount(1);
    await blocked.uncheck();
    await expect(review.getByText('No matching titles', { exact: true })).toBeVisible();

    await search.clear();
    await review.getByRole('button', { name: 'Clear selection', exact: true }).click();
    await selectPage.check();
    await next.click();
    await selectPage.check();
    await expect(selection).toContainText('200 of 200 selected');
    await next.click();
    await expect(rows).toHaveCount(30);
    await expect(selectPage).toBeDisabled();
    await expect(review.getByRole('checkbox', { name: 'Select Quiet title 230', exact: true })).toBeDisabled();
    await previous.click();
    await selectPage.uncheck();
    await expect(selection).toContainText('100 of 200 selected');
    await previous.click();
    await review.getByRole('checkbox', { name: 'Select Quiet title 001', exact: true }).uncheck();
    await next.click();
    await selectPage.check();
    await expect(selection).toContainText('199 of 200 selected');
    await next.click();
    await selectPage.click();
    await expect(selection).toContainText('200 of 200 selected');
    await expect(selectPage).toBeDisabled();
    expect(await selectPage.evaluate(element => element.indeterminate)).toBe(true);
    await expect(review.getByRole('checkbox', { name: 'Select Quiet title 201', exact: true })).toBeChecked();
    await previous.click();
    await selectPage.uncheck();
    await next.click();
    await review.getByRole('checkbox', { name: 'Select Quiet title 230', exact: true }).check();
    await expect(selection).toContainText('101 of 200 selected');
    await pageSize.selectOption('25');
    await expect(range).toHaveText('1–25 of 230 titles');
    await expect(previous).toBeDisabled();
    expect(previewRequests).toBe(1);
    await page.screenshot({ path: path.join(artifactPath, 'cleanup-pagination-desktop.png'), fullPage: true });

    await page.setViewportSize({ width: 390, height: 844 });
    await search.fill('Quiet title 001');
    await review.scrollIntoViewIfNeeded();
    await expect(search).toBeVisible();
    const dimensions = await page.evaluate(() => ({ body: document.body.scrollWidth, viewport: window.innerWidth }));
    expect(dimensions.body).toBeLessThanOrEqual(dimensions.viewport);
    await page.screenshot({ path: path.join(artifactPath, 'cleanup-pagination-mobile.png'), fullPage: true });
    await review.getByRole('button', { name: 'Clear selection', exact: true }).click();
    await expect(selection).toContainText('0 of 200 selected');
    await expect(review.getByRole('button', { name: 'Create draft', exact: true })).toBeDisabled();
  } finally {
    await page.unroute(routePattern, preview);
    await page.setViewportSize(viewport);
    await page.reload();
  }
};
