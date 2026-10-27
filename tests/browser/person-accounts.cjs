const path = require('path');
const { expect } = require('../../src/DavidHome.MediaLibrary.Reporting/Frontend/node_modules/@playwright/test');

module.exports = async function verifyPersonAccounts(page, artifactPath) {
  const origin = new URL(page.url()).origin;
  const session = await (await page.request.get(origin + '/api/v1/auth/session')).json();
  const headers = { 'X-CSRF-TOKEN': session.csrf };
  const readAccounts = async () => (await (await page.request.get(origin + '/api/v1/external-users?pageSize=100')).json()).items;
  const initial = await readAccounts();
  const people = (await (await page.request.get(origin + '/api/v1/people?pageSize=100')).json()).items;
  const target = people.find(person => person.accounts.length > 0);
  const candidate = initial.find(account => account.personId !== target.id && account.provider === 'seerr') || initial.find(account => account.personId !== target.id);
  expect(candidate).toBeTruthy();
  const originalPersonId = candidate.personId;
  let separatePersonId;
  const card = page.locator('.person-card').filter({ has: page.getByRole('heading', { name: target.name, exact: true }) });
  const dialog = page.getByRole('dialog');
  const picker = dialog.getByRole('combobox', { name: 'Find an account to link', exact: true });
  const list = dialog.getByRole('listbox', { name: 'Accounts available to link', exact: true });
  const link = dialog.getByRole('button', { name: 'Link', exact: true });
  const candidateOption = list.locator(`[data-account-id="${candidate.id}"]`);
  const linkedRow = dialog.locator(`.linked-account[data-account-id="${candidate.id}"]`);
  const expectPopupWithinDialog = async () => {
    // Resizing and scrolling reposition the popup on a subsequent Lit update.
    await expect(async () => {
      const popup = await list.boundingBox();
      const container = await dialog.boundingBox();
      expect(popup.y).toBeGreaterThanOrEqual(container.y);
      expect(popup.y + popup.height).toBeLessThanOrEqual(container.y + container.height);
    }).toPass({ timeout: 3000 });
  };
  let releaseDirectory;
  const heldDirectory = new Promise(resolve => { releaseDirectory = resolve; });
  const hold = async route => { await heldDirectory; await route.abort().catch(() => {}); };
  await page.route('**/api/v1/external-users?*', hold);
  try {
    await card.getByRole('button', { name: 'Manage profile', exact: true }).click();
    await expect(dialog.getByText('Loading accounts…', { exact: true })).toBeVisible();
    await page.getByRole('button', { name: 'Close dialog', exact: true }).click();
    await expect(dialog).not.toBeVisible();
  } finally {
    releaseDirectory();
    await page.unroute('**/api/v1/external-users?*', hold);
  }
  try {
    const failed = route => route.fulfill({ status: 503, json: { error: 'Account directory unavailable.' } });
    await page.route('**/api/v1/external-users?*', failed);
    try {
      await card.getByRole('button', { name: 'Manage profile', exact: true }).click();
      await expect(dialog.getByRole('alert')).toContainText('Account directory unavailable.');
    } finally {
      await page.unroute('**/api/v1/external-users?*', failed);
    }
    await dialog.getByRole('button', { name: 'Retry account list', exact: true }).click();
    await expect(picker).toBeEnabled();
    await expect(link).toBeDisabled();
    await page.getByLabel('Display name', { exact: true }).fill(target.name + ' draft');
    await dialog.getByRole('button', { name: 'Show accounts to link', exact: true }).click();
    await expect(list).toBeVisible();
    await expectPopupWithinDialog();
    await expect(list.getByRole('option')).toHaveCount(initial.filter(account => account.personId !== target.id).length);
    await picker.press('Escape');
    await expect(list).not.toBeVisible();
    await expect(dialog).toBeVisible();
    await picker.fill('no-account-matches-this-query');
    await expect(list).toContainText('No matching accounts');
    await expect(link).toBeDisabled();
    // The arrow always opens the complete list, including after an unmatched search.
    await dialog.getByRole('button', { name: 'Show accounts to link', exact: true }).click();
    await dialog.getByRole('button', { name: 'Show accounts to link', exact: true }).click();
    await expect(list.getByRole('option')).toHaveCount(initial.filter(account => account.personId !== target.id).length);
    await picker.fill(candidate.email || candidate.externalId);
    await expect(candidateOption).toBeVisible();
    const candidateIndex = await list.getByRole('option').evaluateAll((options, id) => options.findIndex(option => option.dataset.accountId === id), candidate.id);
    await picker.press('Escape');
    await picker.press('ArrowDown');
    for (let index = 0; index < candidateIndex; index++) await picker.press('ArrowDown');
    await picker.press('Enter');
    await expect(link).toBeEnabled();
    await expect(dialog.locator('#account-link-help')).toContainText('moving it from');
    expect((await readAccounts()).find(account => account.id === candidate.id).personId).toBe(originalPersonId);
    await link.click();
    await expect(linkedRow).toBeVisible();
    await expect(page.getByLabel('Display name', { exact: true })).toHaveValue(target.name + ' draft');
    expect((await readAccounts()).find(account => account.id === candidate.id).personId).toBe(target.id);
    const unlink = linkedRow.getByRole('button', { name: /^Unlink / });
    await unlink.click();
    await expect(unlink).not.toBeVisible();
    await expect(dialog).toBeVisible();
    const detached = (await readAccounts()).find(account => account.id === candidate.id);
    separatePersonId = detached.personId;
    expect(separatePersonId).not.toBe(target.id);
    expect(separatePersonId).not.toBe(originalPersonId);
    const lastUnlink = await page.request.delete(origin + `/api/v1/external-users/${candidate.id}/person?personId=${separatePersonId}`, { headers });
    expect(lastUnlink.status()).toBe(409);
    expect((await lastUnlink.json()).error).toContain('at least one linked account');
    expect((await readAccounts()).find(account => account.id === candidate.id).personId).toBe(separatePersonId);
    await expect(page.getByLabel('Display name', { exact: true })).toHaveValue(target.name + ' draft');
    await picker.fill(candidate.externalId);
    await expect(candidateOption).toBeVisible();
    await page.screenshot({ path: path.join(artifactPath, 'person-account-picker.png'), fullPage: true });
    const viewport = page.viewportSize();
    await page.setViewportSize({ width: 390, height: 844 });
    await picker.scrollIntoViewIfNeeded();
    await expectPopupWithinDialog();
    expect(await dialog.evaluate(element => element.scrollWidth <= element.clientWidth)).toBe(true);
    await page.screenshot({ path: path.join(artifactPath, 'person-account-picker-mobile.png'), fullPage: true });
    await page.setViewportSize(viewport);

    await page.getByRole('button', { name: 'Close dialog', exact: true }).click();
    const directory = await readAccounts();
    const onlyAccount = directory.find(account => account.personId === target.id);
    const singleAccountDirectory = async route => {
      const response = await route.fetch(); const data = await response.json();
      await route.fulfill({ response, json: { ...data, items: data.items.map(person => person.id === target.id ? { ...person, accounts: person.accounts.filter(account => account.id === onlyAccount.id) } : person) } });
    };
    await page.route('**/api/v1/people/browse?*', singleAccountDirectory);
    try {
      await page.reload();
      await card.getByRole('button', { name: 'Manage profile', exact: true }).click();
      await expect(dialog.locator('.linked-account')).toHaveCount(1);
      await expect(picker).toBeEnabled();
      await expect(dialog.getByRole('button', { name: /^Unlink / })).toBeDisabled();
      await expect(dialog.locator('#person-account-unlink-help')).toContainText('must keep at least one linked account');
    } finally {
      await page.unroute('**/api/v1/people/browse?*', singleAccountDirectory);
    }
  } finally {
    if (await dialog.isVisible()) await page.getByRole('button', { name: 'Close dialog', exact: true }).click();
    const current = (await readAccounts()).find(account => account.id === candidate.id);
    if (current.personId !== originalPersonId) {
      const restored = await page.request.put(origin + `/api/v1/external-users/${candidate.id}/person`, { headers, data: { personId: originalPersonId, previousPersonId: current.personId } });
      expect(restored.ok()).toBe(true);
    }
    if (separatePersonId) {
      const merged = await page.request.post(origin + `/api/v1/people/${separatePersonId}/merge`, { headers, data: { targetPersonId: originalPersonId } });
      expect(merged.ok()).toBe(true);
    }
    await page.reload();
  }
};
