const { expect } = require('../../src/DavidHome.Lensarr/Frontend/node_modules/@playwright/test');

module.exports = async function verifyReportsRecipientUi(page) {
  const origin = new URL(page.url()).origin;
  const statuses = ['notices', 'draft', 'waiting', 'ready', 'queued', 'executing'];
  const terminalBefore = Array.from({ length: 140 }, (_, index) => ({
    id: `terminal-before-${index}`,
    name: `Terminal before ${index}`,
    status: index % 2 ? 'cancelled' : 'completed',
  }));
  const activePlans = Array.from({ length: 101 }, (_, index) => ({
    id: `plan-${index}`,
    name: `Synthetic plan ${index}`,
    status: index === 100 ? 'notices' : statuses[index % statuses.length],
  }));
  const terminalAfter = Array.from({ length: 140 }, (_, index) => ({
    id: `terminal-after-${index}`,
    name: `Terminal after ${index}`,
    status: index % 2 ? 'completed' : 'cancelled',
  }));
  const history = [...terminalBefore, ...activePlans, ...terminalAfter];
  let availablePlans = activePlans;
  const activeQueries = [];
  const previewQueries = [];
  const heldSearch = { term: '', entered: null, release: null, request: null };
  const timing = {};
  const errors = [];
  page.on('pageerror', error => errors.push(error.message));

  await page.route('**/api/v1/cleanup/batches?*', async route => {
    const url = new URL(route.request().url());
    if (url.searchParams.get('activity') !== 'active') {
      await route.continue();
      return;
    }
    activeQueries.push(url.toString());
    const pageSize = Number(url.searchParams.get('pageSize'));
    const cursor = url.searchParams.get('cursor');
    const start = cursor ? Number(cursor.replace('active-', '')) : 0;
    const items = availablePlans.slice(start, start + pageSize).map(batch => ({
      ...batch,
      createdAt: '2026-11-16T00:00:00Z',
      targets: [],
      noticeDays: 7,
      noticeRecipientIds: [],
      requireNotices: true,
    }));
    const next = start + items.length;
    await route.fulfill({
      status: 200,
      contentType: 'application/json',
      body: JSON.stringify({
        items,
        hasMore: next < availablePlans.length,
        nextCursor: next < availablePlans.length ? `active-${next}` : null,
        pageSize,
      }),
    });
  });

  await page.route('**/api/v1/reports/*/preview?*', async route => {
    const url = new URL(route.request().url());
    const batchId = url.pathname.split('/').at(-2);
    if (!batchId.startsWith('plan-')) {
      await route.continue();
      return;
    }
    const search = url.searchParams.get('search') ?? '';
    const pageSize = Number(url.searchParams.get('pageSize'));
    previewQueries.push({ batchId, search, pageSize, cursor: url.searchParams.get('cursor') });
    if (heldSearch.term === search && search) {
      heldSearch.entered();
      await heldSearch.request;
    } else if (search === 'Recipient1') {
      await new Promise(resolve => setTimeout(resolve, 350));
    }
    const allRecipients = Array.from({ length: 13 }, (_, index) => ({
      batchId,
      batchName: `Synthetic plan ${batchId.replace('plan-', '')}`,
      batchRevision: 1,
      personId: `recipient-${index}`,
      name: `Recipient${index} Person`,
      email: `recipient${index}@example.test`,
      deleteAfter: null,
      noticeDays: 7,
      requested: [],
      other: [],
      warnings: [],
    }));
    const matching = allRecipients.filter(recipient => recipient.name.toLowerCase().includes(search.toLowerCase()));
    const cursor = url.searchParams.get('cursor');
    const start = cursor ? Number(cursor.replace('recipient-', '')) : 0;
    const items = matching.slice(start, start + pageSize);
    const next = start + items.length;
    await route.fulfill({
      status: 200,
      contentType: 'application/json',
      body: JSON.stringify({
        items: items.map(report => ({ report, artwork: {} })),
        hasMore: next < matching.length,
        nextCursor: next < matching.length ? `recipient-${next}` : null,
        pageSize,
      }),
    }).catch(() => {});
  });

  await page.route('**/api/v1/reports/*/send', route => {
    errors.push('Unexpected notice send request.');
    return route.abort();
  });

  try {
    const started = Date.now();
    await page.evaluate(() => { location.hash = 'reports'; });
    await expect(page.getByRole('heading', { name: 'Give people a heads-up', exact: true })).toBeVisible();
    await page.evaluate(() => {
      const app = document.querySelector('lensarr-app');
      app.session.demo = false;
      app.reports.state.smtpConfigured = true;
      app.requestUpdate();
    });
    const planPicker = page.getByLabel('Report batch', { exact: true });
    await expect(planPicker.locator('option')).toHaveCount(102);
    await expect(page.getByLabel('Search cleanup plans', { exact: true })).toHaveCount(0);
    await expect(page.getByRole('navigation', { name: 'Plans pages', exact: true })).toHaveCount(0);
    expect(activeQueries.length).toBeGreaterThanOrEqual(2);
    expect(activeQueries.every(query => new URL(query).searchParams.get('activity') === 'active')).toBe(true);
    expect(activeQueries.every(query => Number(new URL(query).searchParams.get('pageSize')) === 100)).toBe(true);
    expect(history.filter(batch => batch.status === 'cancelled' || batch.status === 'completed')).toHaveLength(280);
    await expect(planPicker.locator('option').filter({ hasText: 'Cancelled' })).toHaveCount(0);
    await expect(planPicker.locator('option').filter({ hasText: 'Completed' })).toHaveCount(0);
    const firstPageResponse = page.waitForResponse(response => {
      const url = new URL(response.url());
      return url.pathname.endsWith('/plan-100/preview') && !url.searchParams.has('cursor') && !url.searchParams.has('search');
    });
    await planPicker.selectOption('plan-100');
    await expect(page.getByRole('button', { name: 'Send notices', exact: true })).toBeVisible();
    await firstPageResponse;
    const recipientRows = page.locator('.report-select');
    await expect(recipientRows).toHaveCount(6);
    expect(previewQueries.at(-1).pageSize).toBe(6);
    await expect(page.getByLabel('Recipients per page', { exact: true })).toHaveCount(0);
    await expect(page.getByText('6 recipients on this page', { exact: true })).toBeVisible();
    timing.initialReportsPageMs = Date.now() - started;
    expect(timing.initialReportsPageMs).toBeLessThan(1000);

    await page.setViewportSize({ width: 1440, height: 1000 });
    const search = page.getByLabel('Search recipients', { exact: true });
    await search.evaluate(element => { element.dataset.persist = 'reports-search'; });
    await search.click();
    const firstSearchStarted = Date.now();
    const firstSearchResponse = page.waitForResponse(response => {
      const url = new URL(response.url());
      return url.pathname.endsWith('/plan-100/preview') && url.searchParams.get('search') === 'Recipient1';
    });
    await search.pressSequentially('Recipient1');
    await firstSearchResponse;
    await expect(recipientRows).toHaveCount(4);
    expect(await search.evaluate(element => document.activeElement === element && element.selectionStart === element.value.length)).toBe(true);
    expect(await search.getAttribute('data-persist')).toBe('reports-search');
    timing.firstSearchMs = Date.now() - firstSearchStarted;
    expect(timing.firstSearchMs).toBeLessThan(1000);

    const exactSearchStarted = Date.now();
    const exactResponse = page.waitForResponse(response => {
      const url = new URL(response.url());
      return url.pathname.endsWith('/plan-100/preview') && url.searchParams.get('search') === 'Recipient12';
    });
    await search.pressSequentially('2');
    await exactResponse;
    await expect(recipientRows).toHaveCount(1);
    await expect(recipientRows.first()).toContainText('Recipient12 Person');
    expect(await search.evaluate(element => document.activeElement === element && element.selectionStart === element.value.length)).toBe(true);
    expect(await search.getAttribute('data-persist')).toBe('reports-search');
    timing.exactSearchMs = Date.now() - exactSearchStarted;
    expect(timing.exactSearchMs).toBeLessThan(1000);
    await recipientRows.first().click();
    await expect(page.locator('.report-paper h2')).toHaveText('Hello, Recipient12.');

    const emptyResponse = page.waitForResponse(response => {
      const url = new URL(response.url());
      return url.pathname.endsWith('/plan-100/preview') && url.searchParams.get('search') === 'Nobody';
    });
    await search.fill('Nobody');
    await emptyResponse;
    await expect(page.getByText('No matching recipients', { exact: true })).toBeVisible();
    expect(await search.evaluate(element => document.activeElement === element)).toBe(true);
    expect(await search.getAttribute('data-persist')).toBe('reports-search');
    const clearedResponse = page.waitForResponse(response => {
      const url = new URL(response.url());
      return url.pathname.endsWith('/plan-100/preview') && url.searchParams.get('search') === '';
    });
    await search.press('Control+A');
    await search.press('Backspace');
    await clearedResponse;
    await expect(recipientRows).toHaveCount(6);
    expect(await search.evaluate(element => document.activeElement === element && element.value === '')).toBe(true);
    expect(await search.getAttribute('data-persist')).toBe('reports-search');

    await page.locator('[aria-label="Recipients pages"]').getByRole('button', { name: 'Next', exact: true }).click();
    await expect(recipientRows).toHaveCount(6);
    await expect(recipientRows.first()).toContainText('Recipient6 Person');
    await expect(page.getByText('6 recipients on this page', { exact: true })).toBeVisible();
    await page.locator('[aria-label="Recipients pages"]').getByRole('button', { name: 'Next', exact: true }).click();
    await expect(recipientRows).toHaveCount(1);
    await expect(recipientRows.first()).toContainText('Recipient12 Person');
    await expect(page.getByText('1 recipient on this page', { exact: true })).toBeVisible();
    await page.locator('[aria-label="Recipients pages"]').getByRole('button', { name: 'Previous', exact: true }).click();
    await expect(recipientRows.first()).toContainText('Recipient6 Person');

    const searchMove = { term: '', entered: null, release: null, request: null };
    let startedSearch;
    searchMove.entered = () => startedSearch();
    const searchEntered = new Promise(resolve => { startedSearch = resolve; });
    let releaseSearch;
    searchMove.request = new Promise(resolve => { releaseSearch = resolve; });
    searchMove.release = releaseSearch;
    searchMove.term = 'Recipient11';
    Object.assign(heldSearch, searchMove);
    const delayedResponse = page.waitForResponse(response => {
      const url = new URL(response.url());
      return url.pathname.endsWith('/plan-100/preview') && url.searchParams.get('search') === 'Recipient11';
    });
    await search.fill('Recipient11');
    await searchEntered;
    await planPicker.click();
    await planPicker.press('Escape');
    heldSearch.release();
    await delayedResponse;
    await expect(planPicker).toBeFocused();
    await expect(recipientRows).toHaveCount(1);
    await expect(recipientRows.first()).toContainText('Recipient11 Person');
    await recipientRows.first().click();
    await expect(page.locator('.report-paper h2')).toHaveText('Hello, Recipient11.');

    const mobileClearResponse = page.waitForResponse(response => {
      const url = new URL(response.url());
      return url.pathname.endsWith('/plan-100/preview') && url.searchParams.get('search') === '';
    });
    await search.fill('');
    await mobileClearResponse;
    await page.setViewportSize({ width: 390, height: 844 });
    await expect(recipientRows).toHaveCount(6);
    expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(true);
    expect(await page.locator('.report-layout > .card').first().evaluate(element => element.scrollHeight <= element.clientHeight + 1)).toBe(true);

    let obsoleteStarted;
    const obsoleteRequestStarted = new Promise(resolve => { obsoleteStarted = resolve; });
    let releaseObsolete;
    const obsoleteRequest = new Promise(resolve => { releaseObsolete = resolve; });
    heldSearch.term = 'Recipient8';
    heldSearch.entered = obsoleteStarted;
    heldSearch.request = obsoleteRequest;
    heldSearch.release = releaseObsolete;
    await search.fill('Recipient8');
    await obsoleteRequestStarted;
    availablePlans = availablePlans.filter(batch => batch.id !== 'plan-100');
    await page.evaluate(async () => await document.querySelector('lensarr-app').poll());
    heldSearch.release();
    await page.waitForTimeout(100);
    await expect(planPicker).toHaveValue('');
    await expect(page.getByText('This plan is no longer active.', { exact: true })).toBeVisible();
    await expect(page.getByRole('button', { name: 'Send notices', exact: true })).toHaveCount(0);
    await expect(page.locator('.report-paper a')).toHaveCount(0);
    await expect(page.getByLabel('Search recipients', { exact: true })).toHaveCount(0);
    expect(previewQueries.every(query => query.batchId === 'plan-100' || query.batchId.startsWith('plan-'))).toBe(true);

    availablePlans = [];
    await page.evaluate(async () => await document.querySelector('lensarr-app').poll());
    await expect(page.getByText('No active plans.', { exact: true })).toBeVisible();
    await expect(page.getByRole('link', { name: 'Back to plans', exact: true }).first()).toBeVisible();
    await page.setViewportSize({ width: 390, height: 844 });
    expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(true);
    expect(errors).toEqual([]);
    expect(previewQueries.every(query => query.pageSize === 6)).toBe(true);
    console.log(JSON.stringify({ activePlans: 101, surroundingTerminalPlans: 280, recipientsPerPlan: 13, previewRequests: previewQueries.length, planRequests: activeQueries.length, timings: timing, browserErrors: errors }));
  } finally {
    heldSearch.release?.();
    await page.unroute('**/api/v1/cleanup/batches?*');
    await page.unroute('**/api/v1/reports/*/preview?*');
    await page.unroute('**/api/v1/reports/*/send');
    await page.setViewportSize({ width: 1440, height: 1000 });
    await page.goto(`${origin}/#people`);
  }
};
