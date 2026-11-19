const { chromium, expect } = require('../../src/DavidHome.Lensarr/Frontend/node_modules/@playwright/test');

(async () => {
  let input = '';
  for await (const chunk of process.stdin) input += chunk;
  const data = JSON.parse(input);
  const browser = await chromium.launch({ executablePath: process.env.LENSARR_CHROME_PATH || '/usr/bin/google-chrome', headless: true, args: ['--no-sandbox'] });
  try {
    const context = await browser.newContext({ viewport: { width: data.width, height: data.width <= 720 ? 844 : 1000 } });
    const session = await (await context.request.get(`${data.origin}/api/v1/auth/session`)).json();
    expect((await context.request.post(`${data.origin}/api/v1/auth/login`, { headers: { 'X-CSRF-TOKEN': session.csrf }, data: { username: 'notice-admin', password: 'notice-test-password-123' } })).status()).toBe(200);
    const page = await context.newPage();
    const errors = [];
    page.on('pageerror', error => errors.push(error.name));
    let documents = 0;
    let keepReads = 0;
    let writes = 0;
    page.on('request', request => {
      if (request.resourceType() === 'document') documents++;
      if (new URL(request.url()).pathname.endsWith('/keep-requests') && request.method() === 'GET') keepReads++;
    });
    const started = Date.now();
    await page.goto(`${data.origin}/#reports`);
    const row = page.locator(`[data-keep-request="${data.keepId}"]`);
    await expect(row).toContainText('Please retain');
    const keepTitle = row.getByRole('button', { name: 'Keep title', exact: true });
    const keepTitleGeometry = await keepTitle.evaluate(element => {
      const rect = element.getBoundingClientRect();
      return { width: rect.width, height: rect.height };
    });
    expect(keepTitleGeometry.height).toBeLessThan(42);
    expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(true);
    await page.evaluate(() => new Promise(resolve => requestAnimationFrame(() => requestAnimationFrame(resolve))));
    const initialMs = Date.now() - started;
    expect(initialMs).toBeLessThan(1000);
    const initialKeepReads = keepReads;
    const legacy = page.locator(`[data-keep-request="${data.legacyId}"]`);
    await expect(legacy).toContainText('no structured preservation-rule ownership record');
    await expect(legacy.getByRole('button', { name: 'Change answer' })).toHaveCount(0);
    await expect(legacy.getByRole('link')).toHaveAttribute('href', '#exceptions');
    const legacyDecisionMessage = legacy
      .locator('[data-label="Decision"]')
      .getByText(/no structured preservation-rule ownership record/);
    await expect(legacyDecisionMessage).toBeVisible();
    await expect(legacyDecisionMessage).toHaveCount(1);
    const legacySelectionReason = legacy.locator(
      '[data-label="Selection"] .keep-selection-reason',
    );
    const selectionReasonStyle = await legacySelectionReason.evaluate((element) => {
      const style = getComputedStyle(element);
      return {
        position: style.position,
        clip: style.clip,
        width: style.width,
        height: style.height,
        overflow: style.overflow,
      };
    });
    expect(selectionReasonStyle).toEqual({
      position: 'absolute',
      clip: 'rect(0px, 0px, 0px, 0px)',
      width: '1px',
      height: '1px',
      overflow: 'hidden',
    });
    const legacySelection = legacy.locator('[data-label="Selection"] input');
    const descriptionId = await legacySelection.getAttribute('aria-describedby');
    expect(descriptionId).toBeTruthy();
    const descriptionText = await legacySelection.evaluate((element) => {
      const id = element.getAttribute('aria-describedby');
      return id ? element.ownerDocument.getElementById(id)?.textContent : null;
    });
    expect(descriptionText).toContain('no structured preservation-rule ownership record');
    if (data.width > 720) {
      const toolbarAlignment = await page.evaluate(() => {
        const toolbar = document.querySelector('.keep-bulk-toolbar');
        const elements = [
          toolbar.querySelector('.keep-page-selection'),
          toolbar.querySelector('.keep-selection-count'),
          toolbar.querySelector('.keep-bulk-actions button'),
        ];
        return elements.map((element) => {
          const rect = element.getBoundingClientRect();
          return rect.top + rect.height / 2;
        });
      });
      expect(Math.max(...toolbarAlignment) - Math.min(...toolbarAlignment)).toBeLessThan(2);
    }
    const searchStarted = Date.now();
    const filtered = page.waitForResponse(response => new URL(response.url()).pathname.endsWith('/keep-requests') && response.request().method() === 'GET' && response.status() === 200);
    await page.getByRole('searchbox', { name: 'Search keep requests', exact: true }).fill('first');
    const filteredResponse = await filtered;
    await expect(row).toContainText('Please retain');
    await expect(legacy).toContainText('no structured preservation-rule ownership record');
    await page.evaluate(() => new Promise(resolve => requestAnimationFrame(() => requestAnimationFrame(resolve))));
    const filterMs = Date.now() - searchStarted;
    const filterPayloadBytes = (await filteredResponse.body()).length;
    expect(filterMs).toBeLessThan(1000);
    expect(keepReads).toBe(initialKeepReads + 1);
    let release;
    const blocked = new Promise(resolve => { release = resolve; });
    let releaseCorrection;
    let markCorrectionStarted;
    const correctionBlocked = new Promise(resolve => { releaseCorrection = resolve; });
    const correctionStarted = new Promise(resolve => { markCorrectionStarted = resolve; });
    let conflict = false;
    await page.route('**/keep-requests/*/decision', async route => {
      writes++;
      if (writes === 1) await blocked;
      if (writes === 3) {
        markCorrectionStarted();
        await correctionBlocked;
      }
      if (conflict) {
        conflict = false;
        await route.fulfill({ status: 409, contentType: 'application/json', body: JSON.stringify({ error: 'This request changed. Refresh before deciding again.' }) });
      } else await route.continue();
    });
    await row.getByRole('button', { name: 'Keep title', exact: true }).click();
    await expect(row.getByRole('status')).toHaveText('Saving answer…');
    await expect(row.getByRole('button', { name: 'Keep title', exact: true })).toBeDisabled();
    await expect(row.getByRole('button', { name: 'Decline', exact: true })).toBeDisabled();
    expect(writes).toBe(1);
    release();
    await expect(row.getByRole('status')).toContainText('Saved. This exact scope is preserved.');
    const editTrigger = row.getByRole('button', { name: 'Change answer', exact: true });
    const readsBeforeModal = keepReads;
    const editStarted = Date.now();
    await editTrigger.click();
    const dialog = page.getByRole('dialog', { name: 'Change keep decision', exact: true });
    await expect(dialog).toBeVisible();
    const editOpenMs = Date.now() - editStarted;
    expect(editOpenMs).toBeLessThan(1000);
    expect(keepReads).toBe(readsBeforeModal);
    const form = dialog.getByRole('form');
    await expect(form.getByLabel('New answer', { exact: true })).toBeFocused();
    await expect(dialog).toContainText('first asked to keep');
    await expect(dialog).toContainText('Feature 000');
    await expect(dialog).toContainText('Current answer: Keep title');
    await expect(dialog).toContainText('Other rules and the original waiting period remain.');
    await expect(form.getByRole('button', { name: 'Save answer' })).toBeDisabled();
    const editorGeometry = await dialog.evaluate(element => {
      const dialog = element.getBoundingClientRect();
      const textarea = element.querySelector('textarea').getBoundingClientRect();
      return { dialogWidth: dialog.width, textareaWidth: textarea.width, viewportWidth: innerWidth, documentWidth: document.documentElement.scrollWidth };
    });
    expect(editorGeometry.dialogWidth).toBeLessThanOrEqual(editorGeometry.viewportWidth);
    expect(editorGeometry.textareaWidth).toBeGreaterThan(180);
    expect(editorGeometry.documentWidth).toBeLessThanOrEqual(editorGeometry.viewportWidth);
    await page.screenshot({ path: `/tmp/keep-decision-${data.width}-light.png` });
    await page.evaluate(() => { document.documentElement.dataset.theme = 'dark'; });
    await page.screenshot({ path: `/tmp/keep-decision-${data.width}-dark.png` });
    await page.evaluate(() => { document.documentElement.dataset.theme = 'light'; });
    const cancel = dialog.getByRole('button', { name: 'Cancel', exact: true });
    const close = dialog.getByRole('button', { name: 'Close dialog', exact: true });
    await cancel.focus();
    await page.keyboard.press('Tab');
    await expect(close).toBeFocused();
    await page.keyboard.press('Shift+Tab');
    await expect(cancel).toBeFocused();
    await page.keyboard.press('Escape');
    await expect(dialog).toHaveCount(0);
    await expect(editTrigger).toBeFocused();

    await editTrigger.click();
    const reopened = page.getByRole('dialog', { name: 'Change keep decision', exact: true });
    const reopenedForm = reopened.getByRole('form');
    await expect(reopenedForm.getByLabel('New answer', { exact: true })).toBeFocused();
    await reopenedForm.getByLabel('New answer', { exact: true }).selectOption('declined');
    const reason = reopenedForm.getByLabel('Reason for changing this answer', { exact: true });
    await reason.fill('Correct this answer while preserving manual rules');
    conflict = true;
    await reopenedForm.getByRole('button', { name: 'Save answer' }).click();
    await expect(reopened.getByRole('alert')).toContainText('Refresh before deciding again');
    await expect(reason).toHaveValue('Correct this answer while preserving manual rules');
    await reopenedForm.getByRole('button', { name: 'Save answer' }).click();
    await correctionStarted;
    await expect(reopenedForm.getByRole('button', { name: 'Saving answer…', exact: true })).toBeDisabled();
    await expect(reopened.getByRole('button', { name: 'Close dialog', exact: true })).toBeDisabled();
    await page.keyboard.press('Escape');
    await expect(reopened).toBeVisible();
    expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(true);
    releaseCorrection();
    await expect(reopened).toHaveCount(0);
    await expect(editTrigger).toBeFocused();
    await expect(row.getByRole('status')).toContainText('Keep request declined');
    expect(keepReads).toBe(initialKeepReads + 1);
    expect(documents).toBe(1);
    expect(errors).toHaveLength(0);
    expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(true);
    await expect(page.getByRole('searchbox', { name: 'Search keep requests', exact: true })).toHaveValue('first');
    console.log(JSON.stringify({ width: data.width, initialMs, filterMs, editOpenMs, initialKeepReads, filterDataRequests: 1, filterPayloadBytes, decisionPosts: writes, documentLoads: documents, keepButtonGeometry: keepTitleGeometry, editorGeometry, targetedCommittedRow: true, conditions: 'small synthetic Release Kestrel, normal admin login, light/dark modal captures; no SMTP/provider calls; server and serialization timings not separately measured' }));
  } finally {
    await browser.close();
  }
})().catch(error => { console.error(error.stack || String(error)); process.exitCode = 1; });
