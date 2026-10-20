const path = require('path');
const { expect } = require('../../src/DavidHome.MediaLibrary.Reporting/Frontend/node_modules/@playwright/test');

module.exports = async function verifyAiModels(page, artifactPath) {
  const model = page.getByRole('combobox', { name: 'OpenAI model', exact: true });
  const toggle = page.getByRole('button', { name: 'Show OpenAI models', exact: true });
  const choices = page.getByRole('listbox', { name: 'OpenAI model suggestions', exact: true });
  const suggestions = ['gpt-6-luna', 'gpt-6.1-sol', 'gpt-6-astra'];
  const openAll = async () => {
    if (await model.getAttribute('aria-expanded') === 'true') await model.press('Escape');
    await toggle.click();
    await expect(choices).toBeVisible();
    await expect(choices.getByRole('option')).toHaveCount(3);
  };
  await expect(model).toBeVisible();
  await expect(page.locator('ai-settings-panel select')).toHaveCount(0);
  await model.fill('');
  await openAll();
  expect(await choices.getByRole('option').evaluateAll(options => options.map(option => option.dataset.modelId))).toEqual(suggestions);

  await model.fill('balanced');
  await expect(choices.getByRole('option')).toHaveCount(1);
  await expect(choices.getByRole('option')).toContainText('gpt-6.1-sol');
  await model.press('ArrowDown');
  const activeId = await model.getAttribute('aria-activedescendant');
  await expect(page.locator('#' + activeId)).toContainText('gpt-6.1-sol');
  await model.press('Enter');
  await expect(model).toHaveValue('gpt-6.1-sol');
  await expect(choices).not.toBeVisible();

  await model.fill('gpt-6');
  await expect(choices.getByRole('option')).toHaveCount(3);
  await model.press('Enter');
  await expect(model).toHaveValue('gpt-6');
  await expect(choices).not.toBeVisible();

  await model.fill('ft:an-unmatched-custom-model');
  await expect(choices).toContainText('No matching suggestions');
  await model.press('Enter');
  await expect(model).toHaveValue('ft:an-unmatched-custom-model');
  await expect(choices).not.toBeVisible();
  await openAll();
  await expect(model).toHaveValue('ft:an-unmatched-custom-model');
  await model.press('Escape');
  await expect(choices).not.toBeVisible();
  await model.press('ArrowUp');
  await model.press('Enter');
  await expect(model).toHaveValue('gpt-6-astra');

  for (const value of suggestions) {
    await openAll();
    await choices.locator(`[data-model-id="${value}"]`).click();
    await expect(model).toHaveValue(value);
    await expect(choices).not.toBeVisible();
  }
  await openAll();
  await model.press('Tab');
  await expect(choices).not.toBeVisible();
  await openAll();
  await page.getByRole('heading', { name: 'OpenAI rule assistance', exact: true }).click();
  await expect(choices).not.toBeVisible();

  await page.getByRole('checkbox', { name: 'Enable OpenAI assistance', exact: true }).uncheck();
  for (const value of ['gpt-6-luna', 'ft:custom-rule-model:library:example']) {
    if (suggestions.includes(value)) {
      await openAll();
      await choices.locator(`[data-model-id="${value}"]`).click();
    } else await model.fill(value);
    await page.getByRole('button', { name: 'Save AI settings', exact: true }).click();
    await expect(page.locator('.toast[role=status]')).toContainText('Workspace preferences saved.');
    await page.reload();
    await page.getByRole('button', { name: 'AI assistance', exact: true }).click();
    await expect(model).toHaveValue(value);
    await openAll();
    await expect(model).toHaveValue(value);
    await model.press('Escape');
  }
  await openAll();
  await page.screenshot({ path: path.join(artifactPath, 'ai-model-settings.png'), fullPage: true });
  const originalViewport = page.viewportSize();
  try {
    await model.press('Escape');
    await page.setViewportSize({ width: 390, height: 844 });
    await openAll();
    await expect(model).toBeVisible();
    const bounds = await choices.boundingBox();
    expect(bounds).not.toBeNull();
    expect(bounds.x).toBeGreaterThanOrEqual(0);
    expect(bounds.x + bounds.width).toBeLessThanOrEqual(390);
    expect(bounds.y).toBeGreaterThanOrEqual(0);
    expect(bounds.y + bounds.height).toBeLessThanOrEqual(844);
    expect(await page.evaluate(() => document.body.scrollWidth)).toBeLessThanOrEqual(390);
    await page.screenshot({ path: path.join(artifactPath, 'ai-model-settings-mobile.png'), fullPage: true });
  } finally {
    await model.press('Escape');
    await page.setViewportSize(originalViewport);
  }
};
