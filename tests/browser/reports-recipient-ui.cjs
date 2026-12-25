const fs = require('fs');
const path = require('path');
const { expect } = require('../../src/DavidHome.Lensarr/Frontend/node_modules/@playwright/test');

module.exports = async function verifyReportsRecipientUi(page) {
  const origin = new URL(page.url()).origin;
  const gate = async (name, promise) => {
    let timeout;
    try {
      await Promise.race([promise, new Promise((_, reject) => {
        timeout = setTimeout(() => reject(new Error('Pending route gate: ' + name)), 5000);
      })]);
    } finally {
      clearTimeout(timeout);
    }
  };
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
  const auxiliaryQueries = [];
  const heldSearch = { batchId: 'plan-100', term: '', entered: null, release: null, request: null };
  const timing = {};
  const errors = [];
  let holdInitialActiveRead = true;
  let releaseInitialActiveRead;
  let markInitialActiveReadStarted;
  const initialActiveRead = new Promise(resolve => { releaseInitialActiveRead = resolve; });
  const initialActiveReadStarted = new Promise(resolve => { markInitialActiveReadStarted = resolve; });
  let failActiveReads = false;
  let holdEmptyRefresh = false;
  let emptyRefreshStarted;
  let releaseEmptyRefresh;
  const emptyRefreshEntered = new Promise(resolve => { emptyRefreshStarted = resolve; });
  const emptyRefresh = new Promise(resolve => { releaseEmptyRefresh = resolve; });
  page.on('pageerror', error => errors.push(error.message));

  await page.route('**/api/v1/cleanup/batches?*', async route => {
    const url = new URL(route.request().url());
    if (url.searchParams.get('activity') !== 'active') {
      await route.continue();
      return;
    }
    activeQueries.push(url.toString());
    if (holdInitialActiveRead) {
      holdInitialActiveRead = false;
      markInitialActiveReadStarted();
      await initialActiveRead;
    }
    if (holdEmptyRefresh) {
      holdEmptyRefresh = false;
      emptyRefreshStarted();
      await emptyRefresh;
    }
    if (failActiveReads) {
      await route.fulfill({ status: 503, json: { error: 'Synthetic active-plan read failure.' } });
      return;
    }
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

  await page.route('**/api/v1/reports/*/recipient-status?*', async route => {
    const url = new URL(route.request().url());
    const batchId = url.pathname.split('/').at(-2);
    if (!batchId.startsWith('plan-')) {
      await route.continue();
      return;
    }
    const search = url.searchParams.get('search') ?? '';
    const pageSize = Number(url.searchParams.get('pageSize'));
    previewQueries.push({ batchId, search, pageSize, cursor: url.searchParams.get('cursor') });
    if (heldSearch.batchId === batchId && heldSearch.term === search && search) {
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
        items: items.map(report => ({ personId: report.personId, name: report.name, disposition: "eligible", reason: "eligible", action: null, missingEmail: false, systemIdentity: false, requiresReview: false, reviewAcknowledged: false, hasDeliveryHistory: false, deliveryStatus: null, canApprove: false, canExclude: false, report, artwork: {} })),
        summary: { total: 13, eligible: 13, heldReview: 0, heldBlocked: 0, excludable: 0, existing: 0, existingNeedsReview: 0 },
        hasMore: next < matching.length,
        nextCursor: next < matching.length ? `recipient-${next}` : null,
        pageSize,
      }),
    }).catch(() => {});
  });

  // Synthetic plans exercise Send visibility without configuring or sending real mail.
  await page.route('**/api/v1/cleanup/summary', async route => {
    const response = await route.fetch();
    const summary = await response.json();
    await route.fulfill({ response, json: { ...summary, smtpConfigured: true } });
  });

  await page.route('**/api/v1/reports/*/preparation', route => route.fulfill({
    status: 200,
    contentType: 'application/json',
    json: {
      revision: 1,
      summary: { total: 13, eligible: 13, heldReview: 0, heldBlocked: 0, excludable: 0, existing: 0, existingNeedsReview: 0 },
      canQueue: true,
      blocker: null,
    },
  }));

  await page.route('**/api/v1/reports/*/send', route => {
    errors.push('Unexpected notice send request.');
    return route.abort();
  });
  await page.route('**/api/v1/reports/deliveries?*', route => {
    auxiliaryQueries.push('deliveries');
    return route.continue();
  });
  await page.route('**/api/v1/keep-requests?*', route => {
    auxiliaryQueries.push('keep-requests');
    return route.continue();
  });

  try {
    const started = Date.now();
    await page.evaluate(() => { location.hash = 'reports'; });
    await expect.poll(() => activeQueries.length).toBeGreaterThan(0);
    await gate('initialActiveReadStarted', initialActiveReadStarted);
    await expect(page.getByText('Loading your insights…', { exact: true })).toBeVisible();
    await expect(page.getByRole('heading', { name: 'No active cleanup plans', exact: true })).toHaveCount(0);
    expect(auxiliaryQueries).toHaveLength(0);
    releaseInitialActiveRead();
    await expect(page.getByRole('heading', { name: 'Give people a heads-up', exact: true })).toBeVisible();
    await page.evaluate(() => {
      const app = document.querySelector('lensarr-app');
      app.session.demo = false;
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
    const beforeUnselectedPlan = {
      previews: previewQueries.length,
      auxiliary: auxiliaryQueries.length,
    };
    await planPicker.selectOption('');
    await expect(page.getByText('Select an active plan to preview its recipients.', { exact: true })).toBeVisible();
    expect(previewQueries.length).toBe(beforeUnselectedPlan.previews);
    expect(auxiliaryQueries.length).toBe(beforeUnselectedPlan.auxiliary);
    const firstPageResponse = page.waitForResponse(response => {
      const url = new URL(response.url());
      return url.pathname.endsWith('/plan-100/recipient-status') && !url.searchParams.has('cursor') && !url.searchParams.has('search');
    });
    await planPicker.selectOption('plan-100');
    await expect(page.getByRole('button', { name: 'Send notices', exact: true })).toBeVisible();
    await expect(page.getByRole('button', { name: 'Send notices', exact: true })).toHaveCount(1);
    await expect(page.getByRole('button', { name: 'Review recipients', exact: true })).toHaveCount(0);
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
    await page.getByRole('button', { name: 'Send notices', exact: true }).click();
    const reviewDialog = page.getByRole('dialog', { name: 'Review captured recipients', exact: true });
    await expect(reviewDialog).toContainText('13 captured');
    await expect(reviewDialog.getByRole('button', { name: 'Send 13 notices', exact: true })).toBeVisible();
    await reviewDialog.getByRole('button', { name: 'Cancel', exact: true }).click();
    await expect(page.getByRole('button', { name: 'Send notices', exact: true })).toBeFocused();
    await expect(page.getByRole('button', { name: 'Review recipients', exact: true })).toHaveCount(0);

    await search.evaluate(element => { element.dataset.persist = 'reports-search'; });
    await search.click();
    const firstSearchStarted = Date.now();
    const firstSearchResponse = page.waitForResponse(response => {
      const url = new URL(response.url());
      return url.pathname.endsWith('/plan-100/recipient-status') && url.searchParams.get('search') === 'Recipient1';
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
      return url.pathname.endsWith('/plan-100/recipient-status') && url.searchParams.get('search') === 'Recipient12';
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
      return url.pathname.endsWith('/plan-100/recipient-status') && url.searchParams.get('search') === 'Nobody';
    });
    await search.fill('Nobody');
    await emptyResponse;
    await expect(page.getByText('No matching recipients', { exact: true })).toBeVisible();
    expect(await search.evaluate(element => document.activeElement === element)).toBe(true);
    expect(await search.getAttribute('data-persist')).toBe('reports-search');
    const clearedResponse = page.waitForResponse(response => {
      const url = new URL(response.url());
      return url.pathname.endsWith('/plan-100/recipient-status') && url.searchParams.get('search') === '';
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
      return url.pathname.endsWith('/plan-100/recipient-status') && url.searchParams.get('search') === 'Recipient11';
    });
    await search.fill('Recipient11');
    await gate('searchEntered Recipient11', searchEntered);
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
      return url.pathname.endsWith('/plan-100/recipient-status') && url.searchParams.get('search') === '';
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
    await gate('obsoleteRequestStarted Recipient8', obsoleteRequestStarted);
    availablePlans = availablePlans.filter(batch => batch.id !== 'plan-100');
    await gate('active-plan poll', page.evaluate(async () => await document.querySelector('lensarr-app').poll()));
    heldSearch.release();
    await expect(planPicker).toHaveValue('plan-0');
    await expect(page.getByRole('button', { name: 'Send notices', exact: true })).toBeVisible();
    await expect(page.getByLabel('Search recipients', { exact: true })).toBeVisible();
    await expect(page.locator('.report-paper')).not.toContainText('Synthetic plan 100');
    expect(previewQueries.every(query => query.batchId === 'plan-100' || query.batchId.startsWith('plan-'))).toBe(true);

    availablePlans = [];
    const beforeNoPlans = {
      previews: previewQueries.length,
      deliveries: auxiliaryQueries.filter(query => query === 'deliveries').length,
      keepRequests: auxiliaryQueries.filter(query => query === 'keep-requests').length,
    };
    await gate('active-plan poll', page.evaluate(async () => await document.querySelector('lensarr-app').poll()));
    const emptyState = page.locator('.reports-empty-state');
    await expect(emptyState.getByRole('heading', { name: 'No active cleanup plans', exact: true })).toBeVisible();
    await expect(emptyState.getByText('Create or prepare a cleanup plan to review recipients and notices.', { exact: true })).toBeVisible();
    await expect(emptyState.getByRole('link', { name: 'View cleanup plans', exact: true })).toHaveAttribute('href', '#cleanup');
    const emptyBeforeRefresh = await emptyState.elementHandle();
    await emptyState.getByRole('link', { name: 'View cleanup plans', exact: true }).focus();
    holdEmptyRefresh = true;
    const refreshingEmpty = page.evaluate(() => document.querySelector('lensarr-app').poll());
    try {
      await gate('held empty-plan background refresh', emptyRefreshEntered);
      await page.evaluate(async () => {
        const app = document.querySelector('lensarr-app');
        await app.updateComplete;
        await app.querySelector('reports-page').updateComplete;
      });
      const snapshot = await emptyBeforeRefresh.evaluate(element => {
        const app = document.querySelector('lensarr-app');
        const style = getComputedStyle(element);
        return { connected: element.isConnected, paddingLeft: style.paddingLeft, paddingTop: style.paddingTop,
          loading: app.reports.batchListing.state.loading, verified: app.reports.batchOptionsVerified,
          confirmedEmpty: app.reports.hasConfirmedNoActivePlans, generation: app.reports.batchLoadEpoch,
          atMs: performance.now(), focusInEmpty: element.contains(document.activeElement) };
      });
      console.log('Held empty-plan refresh state', JSON.stringify(snapshot));
      expect(snapshot.connected).toBe(true);
      expect(snapshot.verified).toBe(false);
      expect(snapshot.confirmedEmpty).toBe(true);
      expect(snapshot.paddingLeft).toBe('24px');
      expect(snapshot.paddingTop).toBe('24px');
      await expect(emptyState).toHaveAttribute('aria-busy', 'true');
      await expect(emptyState).toBeVisible();
      await expect(emptyState.getByRole('link', { name: 'View cleanup plans', exact: true })).toBeFocused();
    } finally {
      releaseEmptyRefresh();
      await refreshingEmpty;
    }
    await expect(emptyState).toBeVisible();

    await expect(page.getByLabel('Report batch', { exact: true })).toHaveCount(0);
    await expect(page.getByRole('button', { name: 'Send notices', exact: true })).toHaveCount(0);
    await expect(page.getByRole('button', { name: 'Review recipients', exact: true })).toHaveCount(0);
    await expect(page.getByText('Configure recipients’ email', { exact: false })).toHaveCount(0);
    await expect(page.getByText('Email is not configured.', { exact: true })).toHaveCount(0);
    await expect(page.getByLabel('Search recipients', { exact: true })).toHaveCount(0);
    await expect(page.getByLabel('Search names, emails or status', { exact: true })).toHaveCount(0);
    await expect(page.getByRole('heading', { name: 'Email acceptance', exact: true })).toHaveCount(0);
    await expect(page.getByRole('heading', { name: 'Keep requests', exact: true })).toHaveCount(0);
    await expect(page.locator('.report-layout')).toHaveCount(0);
    expect(previewQueries.length).toBe(beforeNoPlans.previews);
    expect(auxiliaryQueries.filter(query => query === 'deliveries').length).toBe(beforeNoPlans.deliveries);
    expect(auxiliaryQueries.filter(query => query === 'keep-requests').length).toBe(beforeNoPlans.keepRequests);

    const screenshotDirectory = process.env.LENSARR_BROWSER_ARTIFACTS;
    if (screenshotDirectory) fs.mkdirSync(screenshotDirectory, { recursive: true });
    for (const width of [1440, 390, 320]) {
      await page.setViewportSize({ width, height: width === 1440 ? 1000 : 844 });
      for (const colorScheme of ['light', 'dark']) {
        await page.emulateMedia({ colorScheme });
        await page.evaluate(() => new Promise(resolve => requestAnimationFrame(() => requestAnimationFrame(resolve))));
        await expect.poll(() => emptyState.evaluate(element => element.getBoundingClientRect().right <= innerWidth)).toBe(true);
        const geometry = await emptyState.evaluate(element => {
          const rect = element.getBoundingClientRect();
          const heading = element.querySelector('h2').getBoundingClientRect();
          const link = element.querySelector('a').getBoundingClientRect();
          const style = getComputedStyle(element);
          return {
            connected: element.isConnected,
            loading: document.querySelector('lensarr-app').reports.batchListing.state.loading,
            paddingLeftCss: style.paddingLeft,
            paddingTopCss: style.paddingTop,
            paddingLeft: parseFloat(style.paddingLeft),
            paddingTop: parseFloat(style.paddingTop),
            headingLeft: heading.left - rect.left,
            headingTop: heading.top - rect.top,
            linkHeight: link.height,
            linkPaddingInline: getComputedStyle(element.querySelector('a')).paddingInline,
            overflow: document.documentElement.scrollWidth > innerWidth,
          };
        });
        if (!Number.isFinite(geometry.paddingLeft) || !Number.isFinite(geometry.paddingTop)) console.error('Empty reports geometry state', JSON.stringify(geometry));
        expect(geometry.paddingLeft).toBe(24);
        expect(geometry.paddingTop).toBe(24);
        expect(geometry.headingLeft).toBeGreaterThanOrEqual(24);
        expect(geometry.headingTop).toBeGreaterThanOrEqual(24);
        expect(geometry.linkHeight).toBeGreaterThanOrEqual(26);
        expect(geometry.linkPaddingInline).toBe('10px');
        expect(geometry.overflow).toBe(false);
        if (screenshotDirectory) {
          await page.screenshot({
            path: path.join(screenshotDirectory, `reports-no-active-${width}-${colorScheme}.png`),
            fullPage: true,
            animations: 'disabled',
          });
        }
      }
    }
    const emptyCta = emptyState.getByRole('link', { name: 'View cleanup plans', exact: true });
    await emptyCta.focus();
    await expect(emptyCta).toBeFocused();
    expect(await emptyCta.getAttribute('href')).toBe('#cleanup');

    const activeResponse = (status) => page.waitForResponse(response => {
      const url = new URL(response.url());
      return url.pathname === '/api/v1/cleanup/batches' && url.searchParams.get('activity') === 'active' && response.status() === status;
    }, { timeout: 12000 });
    failActiveReads = true;
    const failedRead = activeResponse(503);
    await gate('active-plan poll', page.evaluate(async () => await document.querySelector('lensarr-app').poll()));
    await failedRead;
    await expect(page.getByRole('alert')).toContainText('Active plans could not be loaded.');
    await expect(emptyState).toHaveCount(0);
    await expect(page.getByRole('link', { name: 'View cleanup plans', exact: true })).toHaveCount(0);
    await expect(page.getByLabel('Search names, emails or status', { exact: true })).toHaveCount(0);
    await expect(page.getByLabel('Search recipients', { exact: true })).toHaveCount(0);
    expect(previewQueries.length).toBe(beforeNoPlans.previews);
    expect(auxiliaryQueries.filter(query => query === 'deliveries').length).toBe(beforeNoPlans.deliveries);
    expect(auxiliaryQueries.filter(query => query === 'keep-requests').length).toBe(beforeNoPlans.keepRequests);
    const retryRead = activeResponse(200);
    failActiveReads = false;
    await page.getByRole('button', { name: 'Retry', exact: true }).click();
    await retryRead;
    await expect(emptyState.getByRole('heading', { name: 'No active cleanup plans', exact: true })).toBeVisible();
    await expect(page.getByRole('alert')).toHaveCount(0);

    failActiveReads = true;
    const automaticFailure = activeResponse(503);
    await gate('automatic-recovery outage', page.evaluate(async () => await document.querySelector('lensarr-app').poll()));
    await automaticFailure;
    await expect(page.getByRole('alert')).toContainText('Active plans could not be loaded.');
    const automaticRecovery = activeResponse(200);
    failActiveReads = false;
    await automaticRecovery;
    await expect(emptyState.getByRole('heading', { name: 'No active cleanup plans', exact: true })).toBeVisible();
    await expect(page.getByRole('alert')).toHaveCount(0);
    expect(errors).toEqual([]);
    expect(previewQueries.every(query => query.pageSize === 6)).toBe(true);
    console.log(JSON.stringify({ activePlans: 101, surroundingTerminalPlans: 280, recipientsPerPlan: 13, previewRequests: previewQueries.length, planRequests: activeQueries.length, timings: timing, browserErrors: errors }));
  } finally {
    releaseInitialActiveRead();
    heldSearch.release?.();
    await page.unroute('**/api/v1/cleanup/batches?*');
    await page.unroute('**/api/v1/reports/*/recipient-status?*');
    await page.unroute('**/api/v1/reports/*/send');
    await page.unroute('**/api/v1/cleanup/summary');
    await page.unroute('**/api/v1/reports/deliveries?*');
    await page.unroute('**/api/v1/keep-requests?*');
    await page.setViewportSize({ width: 1440, height: 1000 });
    await page.goto(`${origin}/#people`);
  }
};
