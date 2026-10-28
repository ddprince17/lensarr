const path = require('path');
const { expect } = require('../../src/DavidHome.Lensarr/Frontend/node_modules/@playwright/test');

module.exports = async function verifyPreservationTitles(page, artifactPath) {
  const viewport = page.viewportSize();
  const response = await page.request.get(new URL('/api/v1/exceptions/titles?pageSize=50', page.url()).href);
  expect(response.ok()).toBe(true);
  const catalog = (await response.json()).items;
  const find = name => catalog.find(title => title.title === name);
  const aiRoute = '**/api/v1/exceptions/titles/ai-draft';
  const proposal = {
    items: ['Paddington 2', 'WALL·E', 'Parasite'].map(name => ({ title: find(name), reason: name === 'Parasite' ? 'Review this deliberately questionable fixture suggestion.' : 'Family title; review imported ratings.' })),
    explanation: 'Review the proposed audience classification before adding titles.',
    unresolvedTerms: ['Audience suitability needs administrator review.'], catalogCount: catalog.length,
  };
  const suggest = route => route.fulfill({ status: 200, contentType: 'application/json', json: proposal });
  await page.route(aiRoute, suggest);
  let release;
  try {
    await page.getByRole('button', { name: 'Add preservation rule', exact: true }).click();
    const dialog = page.getByRole('dialog');
    await dialog.getByLabel('Rule name', { exact: true }).fill('Reviewed individual favourites');
    await dialog.getByRole('button', { name: 'Individual titles', exact: true }).click();
    const picker = dialog.locator('preservation-title-picker');
    const search = picker.getByRole('combobox', { name: 'Search all titles', exact: true });
    const selected = dialog.getByRole('list', { name: 'Selected preservation titles', exact: true });
    await picker.getByRole('button', { name: 'Show available titles', exact: true }).click();
    await expect(picker.getByRole('option')).toHaveCount(24);
    const more = picker.getByRole('button', { name: /Load more titles/ });
    await more.focus();
    await more.press('Enter');
    await expect(picker.getByRole('option')).toHaveCount(catalog.length);

    async function add(name, keyboard = false) {
      await search.fill(name);
      const option = picker.getByRole('option').filter({ hasText: name });
      await expect(option).toHaveCount(1);
      if (keyboard) { await search.press('ArrowDown'); await search.press('Enter'); }
      else await option.click();
      await picker.getByRole('button', { name: 'Add title', exact: true }).click();
      await expect(selected).toContainText(name);
    }
    await search.fill('Paddington');
    await picker.getByRole('option').filter({ hasText: 'Paddington 2' }).click();
    await expect(selected).toHaveCount(0);
    await expect(dialog.getByRole('button', { name: 'Save reviewed exception', exact: true })).toBeDisabled();
    await picker.getByRole('button', { name: 'Add title', exact: true }).click();
    await add('Bluey', true);
    await expect(selected.locator('li')).toHaveCount(2);
    await search.fill('Paddington');
    await expect(picker.getByRole('option').filter({ hasText: 'Paddington 2' })).toBeDisabled();
    await search.press('Escape');
    await expect(dialog).toBeVisible();

    await dialog.getByText('Suggest individual titles with AI', { exact: true }).click();
    await dialog.getByLabel('Which titles should be preserved?', { exact: true }).fill('Preserve movies for children, especially animated ones.');
    await dialog.getByRole('button', { name: 'Use connected OpenAI', exact: true }).click();
    await dialog.getByRole('button', { name: 'Suggest titles', exact: true }).click();
    const proposals = dialog.getByRole('region', { name: 'AI title suggestions', exact: true });
    await expect(proposals).toContainText('3 suggested titles');
    await expect(selected.locator('li')).toHaveCount(2);
    await expect(proposals.getByRole('checkbox', { name: 'Add suggested title Paddington 2', exact: true })).toBeDisabled();
    await proposals.getByRole('checkbox', { name: 'Add suggested title Parasite', exact: true }).uncheck();
    await proposals.getByRole('button', { name: 'Add selected suggestions (1)', exact: true }).click();
    await expect(selected.locator('li')).toHaveCount(3);
    await expect(selected).toContainText('WALL·E');
    await expect(selected).not.toContainText('Parasite');
    await page.screenshot({ path: path.join(artifactPath, 'individual-title-proposals-desktop.png'), fullPage: true });
    await page.setViewportSize({ width: 390, height: 844 });
    const bounds = await dialog.evaluate(element => ({ width: element.scrollWidth, visible: element.clientWidth }));
    expect(bounds.width).toBeLessThanOrEqual(bounds.visible + 1);
    await page.screenshot({ path: path.join(artifactPath, 'individual-title-proposals-mobile.png'), fullPage: true });
    await page.setViewportSize(viewport);
    const saved = page.waitForRequest(request => request.method() === 'PUT' && request.url().includes('/api/v1/exceptions/'));
    await dialog.getByRole('button', { name: 'Save reviewed exception', exact: true }).click();
    const body = (await saved).postDataJSON();
    expect(body.itemKeys).toHaveLength(3);
    expect(body.itemKey).toBe(null);
    expect(body.rule).toBe(null);
    await expect(dialog).not.toBeVisible();
    const row = page.getByRole('row').filter({ hasText: 'Reviewed individual favourites' });
    await expect(row).toContainText('3 individual titles');
    await row.getByRole('button', { name: 'Edit', exact: true }).click();
    await expect(selected.locator('li')).toHaveCount(3);
    await expect(selected).toContainText('Bluey');
    await dialog.getByRole('button', { name: 'Remove selected title Bluey', exact: true }).click();
    await dialog.getByRole('button', { name: 'Save reviewed exception', exact: true }).click();
    await expect(dialog).not.toBeVisible();
    await expect(row).toContainText('2 individual titles');

    await page.unroute(aiRoute, suggest);
    const held = route => new Promise(resolve => { release = () => { route.fulfill({ status: 200, json: proposal }).catch(() => {}).finally(resolve); }; });
    await page.route(aiRoute, held);
    await row.getByRole('button', { name: 'Edit', exact: true }).click();
    await expect(selected).toContainText('WALL·E');
    await dialog.getByText('Suggest individual titles with AI', { exact: true }).click();
    await dialog.getByRole('button', { name: 'Suggest titles', exact: true }).click();
    await expect(dialog.getByText('Reviewing the available catalog…', { exact: true })).toBeVisible();
    await dialog.getByRole('button', { name: 'Close dialog', exact: true }).click();
    await expect(dialog).not.toBeVisible();
    await expect.poll(() => typeof release).toBe('function');
    release();
    await page.unroute(aiRoute, held);
    await row.getByRole('button', { name: 'Remove', exact: true }).click();
    await page.getByLabel('Type REMOVE RULE to confirm', { exact: true }).fill('REMOVE RULE');
    await page.getByRole('button', { name: 'Confirm', exact: true }).click();
    await expect(dialog).not.toBeVisible();
  } finally {
    if (release) release();
    await page.unroute(aiRoute);
    await page.setViewportSize(viewport);
  }
};
